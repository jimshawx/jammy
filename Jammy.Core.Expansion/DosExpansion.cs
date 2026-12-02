using Jammy.AmigaTypes;
using Jammy.Assembler;
using Jammy.Core.Interface.Interfaces;
using Jammy.Core.Memory;
using Jammy.Core.Types;
using Jammy.Core.Types.Types;
using Jammy.Core.Types.Types.Breakpoints;
using Jammy.Extensions.Extensions;
using Jammy.Interface;
using Microsoft.Extensions.Logging;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using DateTime = System.DateTime;

/*
	Copyright 2020-2026 James Shaw. All Rights Reserved.
*/

namespace Jammy.Core.Expansion
{
	public interface IDosExpansion { }

	public class DosExpansion : IExpansionROM
	{
		private readonly IAssembler assembler;
		private readonly ILogger<TestExpansion> logger;

		public readonly string serial;
		private readonly string volumeName;

		public DosExpansion(IAssembler assembler, ILogger<TestExpansion> logger, string serial, string volumeName)
		{
			this.assembler = assembler;
			this.logger = logger;
			this.serial = serial;
			this.volumeName = volumeName;
		}

		public ZorroConfiguration GetConfiguration()
		{
			//add a 64KB Zorro II expansion with an autoboot ROM
			float v = 0.0625f;
			var cfg = new ZorroConfiguration
			{
				Config = ZorroExpansion.ConfigForSize(ZorroExpansion.BaseConfig_Z2, v, ZorroConfiguration.MakeSerial(serial)),
				Name = $"{v}MB ZII DOS ROM Expansion",
				Size = (uint)(v * 1024.0f * 1024.0f),
			};

			//indicate there's an autoboot ROM, and not to link to free pool
			cfg.Config[0] |= 0b00010000;
			cfg.Config[0] &= 0b11011111;

			//indicate there's a DiagArea
			cfg.Config[0xA] = 0;
			cfg.Config[0xB] = 0x40;

			return cfg;
		}

		public void PopulateROM(IDebuggableMemory zorroRAM, ZorroConfiguration configuration)
		{
			string asm = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "DosExpansion.s"), Encoding.UTF8);
			asm = asm.Replace("MYDEV", volumeName);
			int unitNo = volumeName[volumeName.Length-1] - '0';
			asm = asm.Replace("$00fffffe", $"${0xfffffe-unitNo*2:X8}");

			logger.LogTrace(asm);
			var r = assembler.Assemble(asm);
			logger.LogTrace(r.ToString());

			if (!r.HasErrors())
			{
				uint address = 0;
				foreach (var w in r.Program)
				{
					zorroRAM.DebugWrite(address, w, Size.Word);
					address += 2;
				}
			}
			else
			{
				logger.LogTrace("Assembly Failed");
				foreach (var e in r.Errors)
					logger.LogTrace(e.Text);
			}
		}
	}

	public class DosExpansionDebugHandler : ZorroDebugHandler
	{
		private readonly IDebugger debugger;
		private readonly ILogger<DosExpansionDebugHandler> logger;
		private readonly string serial;
		private string volumeName;
		private readonly IObjectMapper objectMapper;
		private readonly ICPU cpu;
		private readonly IDebugMemoryMapper memory;
		private readonly IAssembler assembler;
		private ZorroConfiguration configuration;
		private readonly string rootDir;
		private readonly uint unitNo;

		public DosExpansionDebugHandler(IDebugger debugger, IZorroExpansionRegistry registry,
			IObjectMapper objectMapper, ICPU cpu, IDebugMemoryMapper memory, IAssembler assembler,
			ILogger<DosExpansionDebugHandler> logger, string serial, string volumeName, string rootDir, int unitNo) : base(registry, serial)
		{
			this.debugger = debugger;
			this.logger = logger;
			this.serial = serial;
			this.volumeName = volumeName.ToUpper();
			this.objectMapper = objectMapper;
			this.cpu = cpu;
			this.memory = memory;
			this.assembler = assembler;
			this.rootDir = Paths.GetCandidateDirectory(rootDir, "");
			this.unitNo = (uint)unitNo;
		}

		private bool volumeLinked = false;
		private uint myVolumeNodeBPTR = 0;
		private bool deviceIsDead = false;

		private class MyLockInfo
		{
			public string FullPath { get; set; }
			public uint Size { get; set; }
			public uint LockKey { get; set; }
			public bool Freed { get; set; }

			public override string ToString()
			{
				return $"{LockKey:X8} {Size:X8} {FullPath} {(Freed ? "FREE" : "")}";
			}
		}

		private class MyFileInfo
		{
			public uint id;
			public Stream stream;
			public string amigaPath;
			public string hostPath;
		}

		private string UnwindExtraSlashes(string searchPath)
		{
			//what to do here, with // or /// etc inside the combined path
			//cd dir//dirsibling is definitely a thing
			//remove one level of hierarchy at a time
			while (searchPath != null && searchPath.Contains("//"))
			{
				int i = searchPath.IndexOf("//");
				string p0 = searchPath.Substring(0, i);
				string p1 = searchPath.Substring(i + 1);
				logger.LogTrace($"RELATIVE {searchPath} {p0} {p1}");
				searchPath = AmigaParentPath(p0);
				if (searchPath != null) searchPath += p1;
			}
			return searchPath;
		}

		//turn an Amiga path like df0:dir1/dir2 into a host path, like c:\source\jammy\hd\dir1\dir2
		private string MakeHostPath(string amigaPath)
		{
			string fromPath = amigaPath;

			amigaPath = UnwindExtraSlashes(amigaPath);
			if (amigaPath == null) return null;

			//the bit up to the last colon
			int t = amigaPath.LastIndexOf(':');
			if (t != -1)
				amigaPath = amigaPath.Substring(t + 1);

			if (OperatingSystem.IsWindows())
			{
				//these characters are invalid in paths on Windows
				char[] badChars = { '\\', '*', '?', '"', '<', '>', '|', ':' };
				foreach (var c in badChars)
				{
					if (amigaPath.Contains(c))
						return null;
				}
			}

			logger.LogTrace($"AMIGA PATH {amigaPath}");

			//need to search the directory caches for
			//the amiga filename to get the host filename

			//start with the Host root path from the settings
			string hostPath = rootDir;
			string[] amigaBits = amigaPath.Split('/');
			foreach (string amigaBit in amigaBits)
			{
				var dc = GetDirCache(hostPath, logger);

				string hostBit = dc.AmigaToHost(amigaBit);
				if (hostBit == null)
					hostPath = Path.Combine(hostPath, amigaBit);
				else
					hostPath = Path.Combine(hostPath, hostBit);
			}

			logger.LogTrace($"->HOST PATH {hostPath}");

			//path would escape the sandbox?
			if (IsSandboxEscape(hostPath))
				return null;

			logger.LogTrace($"{fromPath}->{hostPath}");

			return hostPath;
		}

		private bool IsSandboxEscape(string combinedPath)
		{
			string basePath = Path.GetFullPath(rootDir);

			if (!basePath.EndsWith(Path.DirectorySeparatorChar))
				basePath += Path.DirectorySeparatorChar;

			string resolvedPath = Path.GetFullPath(combinedPath);

			if (!resolvedPath.EndsWith(Path.DirectorySeparatorChar))
				resolvedPath += Path.DirectorySeparatorChar;

			return !resolvedPath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase);
		}

		private class MyDirCache
		{
			public MyDirCache(string hostPath, ILogger logger)
			{
				try
				{ 
					logger.LogTrace($"DirCache {hostPath}");

					var dirs = Directory.GetDirectories(hostPath);
					var fils = Directory.GetFiles(hostPath);

					foreach (var d in dirs)
					{
						//logger.LogTrace($"D {d}");
						dirEntries.Add(new MyDirEntry { HostName = MungeName(d), IsDirectory = true, Stamp = DirDate(d) });
					}
					foreach (var f in fils)
					{
						//logger.LogTrace($"F {f}");
						dirEntries.Add(new MyDirEntry { HostName = MungeName(f), IsDirectory = false, Size = FileLen(f), Stamp = FileDate(f) });
					}
					BuildDirMap();
				}
				catch (Exception ex)
				{
					logger.LogTrace($"{ex}");
					logger.LogTrace($"Can't build dir cache {hostPath}");
				}
			}

			private uint FileLen(string p)
			{
				var f = new FileInfo(p);
				return (uint)f.Length;
			}

			private DateTime FileDate(string p)
			{
				var f = new FileInfo(p);
				return f.CreationTime;
			}

			private DateTime DirDate(string p)
			{
				var f = new DirectoryInfo(p);
				return f.CreationTime;
			}

			private string MungeName(string p)
			{
				p = Path.GetFileName(p);
				//p = p.Replace('\\', '/');
				//p = p.Length <= 30 ? p : p.Substring(0, 30);
				return p;
			}

			private static byte[] ToAmigaFileNameBytes(string name)
			{
				byte[] bytes = Encoding.Latin1.GetBytes(name);

				foreach (ref byte b in bytes.AsSpan())
					if (b is (byte)'?' or (byte)':' or < 0x20 or (>= 0x7F and <= 0x9F))
						b = (byte)'_';

				return bytes;
			}

			private static string ToAmigaFileName(string name) => Encoding.Latin1.GetString(ToAmigaFileNameBytes(name));

			private const string B32 = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

			private const int HashLen = 4;		// 5 bits per character; 32 bits of hash used, so up to 6 fits in the uint
			private const int TailMax = 10;		// maximum size of the kept tail
			private const int HeadMin = 7;		// minimum size of the kept head

			private static string HashStr(string hostName)
			{
				byte[] d = SHA1.HashData(Encoding.UTF8.GetBytes(hostName));
				uint v = BinaryPrimitives.ReadUInt32LittleEndian(d);
				var sb = new StringBuilder(HashLen);
				for (int i = 0; i < HashLen; i++) { sb.Append(B32[(int)(v & 31)]); v >>= 5; }
				return sb.ToString();
			}

			private static string ToAmigaName(string hostName, out bool mangled, int limit = 30)
			{
				//remove any invalid characters
				string s = ToAmigaFileName(hostName);

				//short enough to fit?
				mangled = s != hostName;
				if (s.Length < limit) return s;

				//too long, insert a hash token in the filename
				mangled = true;

				int dot = s.LastIndexOf('.');
				string ext = (dot > 0 && s.Length - dot <= 8) ? s.Substring(dot) : "";
				string stem = s.Substring(0, s.Length - ext.Length);

				int budget = limit - ext.Length - (1 + HashLen); // "~" + hash
				int tailLen = Math.Max(0, Math.Min(TailMax, budget - HeadMin));
				int headLen = budget - tailLen;

				string kept;
				if (stem.Length <= budget)
					kept = stem;
				else if (tailLen == 0)
					kept = stem.Substring(0, headLen);
				else
					kept = stem.Substring(0, headLen-1) + "-" + stem.Substring(stem.Length - tailLen);

				return kept + "~" + HashStr(hostName) + ext;
			}

			private void BuildDirMap()
			{
				//every file in dirEntries needs to get put in nameMapping
				//they must be unique, less than 30 long, no invalid characters, and case insensitive
				
				var distinct = dirEntries.Select(x=>
					{ 
						string amigaName = ToAmigaName(x.HostName, out _);
						return new { hostName = x.HostName, hashed = amigaName.ToLower(), caseHashed = amigaName };
					})
					.GroupBy(x=>x.hashed)
					.ToDictionary(x=>x.Key, x=>x.Select(z=> new { hostName = z.hostName, caseHashed = z.caseHashed } ).ToList());

				//the indistinct ones will be those hashed names that map to multiple files
				//the only way that happens is if two names were the same after hashing and lower case
				//so the only thing to do is to separate them by forcibly hashing them
				foreach (var tieBreak in distinct.Where(x => x.Value.Count > 1).ToList())
				{
					//remove the original hashed name
					distinct.Remove(tieBreak.Key);

					//for each filename that matched to the non-unique key, re-key them (force them to hash)
					foreach (var tie in tieBreak.Value)
					{
						if (!distinct.TryAdd(ToAmigaName(tie.hostName, out _, int.MaxValue).ToLower(), [ tie ]))
							throw new InvalidOperationException($"Filename HASH Collision {tie}");
					}
				}
				//should now be totally distinct

				var hostToAmiga = new Dictionary<string, string>();
				foreach (var f in distinct)
				{ 
					amigaToHost.Add(f.Key, f.Value.Single().hostName);
					hostToAmiga.Add(f.Value.Single().hostName, f.Value.Single().caseHashed);
				}

				foreach (var entry in dirEntries)
					entry.AmigaName = hostToAmiga[entry.HostName];
			}

			public class MyDirEntry
			{
				public string AmigaName { get; set; }
				public string HostName { get; set; }
				public bool IsDirectory { get; set; }
				public uint Size { get; set; }
				public DateTime Stamp { get; set; }
			}

			private readonly List<MyDirEntry> dirEntries = new List<MyDirEntry>();
			private readonly Dictionary<string, string> amigaToHost = new Dictionary<string, string>();

			public MyDirEntry Next()
			{
				if (dirEntries.Count == 0) return null;
				var d = dirEntries[0];
				dirEntries.RemoveAt(0);
				return d;
			}

			public string AmigaToHost(string amiga)
			{
				if (amigaToHost.TryGetValue(amiga.ToLower(), out string host))
					return host;
				return null;
			}
		}

		private class DirStoreEntry
		{
			public MyDirCache dirCache;
			public DateTime validTime;
		}

		private Dictionary<string, DirStoreEntry> dirStore = new Dictionary<string, DirStoreEntry>();
		private const int cacheValidTimeSeconds = 2;

		private MyDirCache GetDirCache(string hostPath, ILogger logger)
		{
			//prune stale cache entries
			var now = DateTime.Now;
			foreach (var key in dirStore.Keys.ToList())
				if ((now - dirStore[key].validTime).Seconds > cacheValidTimeSeconds)
					dirStore.Remove(key);

			//is there an entry for this path?
			if (dirStore.TryGetValue(hostPath, out var cacheEntry))
			{
				logger.LogTrace($"CACHE HIT {hostPath}");
				return cacheEntry.dirCache;
			}

			logger.LogTrace($"CACHE MISS {hostPath}");
			//create a new entry
			cacheEntry = new DirStoreEntry
				{
					dirCache = new MyDirCache(hostPath, logger),
					validTime = now
				};

			//cache it
			dirStore.Add(hostPath, cacheEntry);

			return cacheEntry.dirCache;;
		}

		private enum DOSAction : uint
		{ 
			ACTION_NIL = 0,
			ACTION_GET_BLOCK = 2,
			ACTION_SET_MAP = 4,
			ACTION_DIE = 5,
			ACTION_EVENT = 6,
			ACTION_CURRENT_VOLUME = 7,
			ACTION_LOCATE_OBJECT = 8,
			ACTION_RENAME_DISK = 9,
			ACTION_FREE_LOCK = 15,
			ACTION_DELETE_OBJECT = 16,
			ACTION_RENAME_OBJECT = 17,
			ACTION_MORE_CACHE = 18,
			ACTION_COPY_DIR = 19,
			ACTION_WAIT_CHAR = 20,
			ACTION_SET_PROTECT = 21,
			ACTION_CREATE_DIR = 22,
			ACTION_EXAMINE_OBJECT = 23,
			ACTION_EXAMINE_NEXT = 24,
			ACTION_DISK_INFO = 25,
			ACTION_INFO = 26,
			ACTION_FLUSH = 27,
			ACTION_SET_COMMENT = 28,
			ACTION_PARENT = 29,
			ACTION_TIMER = 30,
			ACTION_INHIBIT = 31,
			ACTION_DISK_TYPE = 32,
			ACTION_DISK_CHANGE = 33,
			ACTION_SET_DATE = 34,
			ACTION_SAME_LOCK = 40,
			ACTION_READ = 82,
			ACTION_WRITE = 87,
			ACTION_SCREEN_MODE = 994,
			ACTION_CHANGE_SIGNAL = 995,
			ACTION_READ_RETURN = 1001,
			ACTION_WRITE_RETURN = 1002,
			ACTION_FINDUPDATE = 1004,
			ACTION_FINDINPUT = 1005,
			ACTION_FINDOUTPUT = 1006,
			ACTION_END = 1007,
			ACTION_SEEK = 1008,
			ACTION_FORMAT = 1020,
			ACTION_MAKE_LINK = 1021,
			ACTION_SET_FILE_SIZE = 1022,
			ACTION_WRITE_PROTECT = 1023,
			ACTION_READ_LINK = 1024,
			ACTION_FH_FROM_LOCK = 1026,
			ACTION_IS_FILESYSTEM = 1027,

			//beyond here unhandled
			ACTION_CHANGE_MODE = 1028,
			ACTION_COPY_DIR_FH = 1030,
			ACTION_PARENT_FH = 1031,
			ACTION_EXAMINE_ALL = 1033,
			ACTION_EXAMINE_FH = 1034,
			ACTION_LOCK_RECORD = 2008,
			ACTION_FREE_RECORD = 2009,
			ACTION_ADD_NOTIFY = 4097,
			ACTION_REMOVE_NOTIFY = 4098,

			ACTION_MAXIMUM_HANDLED = ACTION_IS_FILESYSTEM,
			ACTION_MAXIMUM_KNOWN = ACTION_REMOVE_NOTIFY
		};

		private const uint DOSTRUE = 0xffffffff;
		private const int DOSFAIL = 0;

		private const uint SHARED_LOCK = 0xFFFFFFFE;//-2

		private enum DOSError : uint
		{ 
			ERROR_NO_FREE_STORE = 103,
			ERROR_TASK_TABLE_FULL = 105,
			ERROR_LINE_TOO_LONG = 120,
			ERROR_FILE_NOT_OBJECT = 121,
			ERROR_INVALID_RESIDENT_LIBRARY = 122,
			ERROR_OBJECT_IN_USE = 202,
			ERROR_OBJECT_EXISTS = 203,
			ERROR_OBJECT_NOT_FOUND = 205,
			ERROR_ACTION_NOT_KNOWN = 209,
			ERROR_INVALID_COMPONENT_NAME = 210,
			ERROR_INVALID_LOCK = 211,
			ERROR_OBJECT_WRONG_TYPE = 212,
			ERROR_DISK_NOT_VALIDATED = 213,
			ERROR_DISK_WRITE_PROTECTED = 214,
			ERROR_RENAME_ACROSS_DEVICES = 215,
			ERROR_DIRECTORY_NOT_EMPTY = 216,
			ERROR_DEVICE_NOT_MOUNTED = 218,
			ERROR_SEEK_ERROR = 219,
			ERROR_COMMENT_TOO_BIG = 220,
			ERROR_DISK_FULL = 221,
			ERROR_DELETE_PROTECTED = 222,
			ERROR_WRITE_PROTECTED = 223,
			ERROR_READ_PROTECTED = 224,
			ERROR_NOT_A_DOS_DISK = 225,
			ERROR_NO_DISK = 226,
			ERROR_NO_MORE_ENTRIES = 232,

			ERROR_OBJECT_LINKED = 234,
			ERROR_BAD_HUN = 235,
			ERROR_NOT_IMPLEMENTED = 236,
			ERROR_RECORD_NOT_LOCKED = 240,
			ERROR_LOCK_COLLISION = 241,
			ERROR_LOCK_TIMEOUT = 242,
			ERROR_UNLOCK_ERROR = 243,
		};

		private const int ST_ROOT = 1;
		private const int ST_USERDIR = 2;
		private const int ST_SOFTLINK = 3;
		private const int ST_LINKDIR = 4;
		private const int ST_FILE = -3;
		private const int ST_LINKFILE = -4;

		private const uint ID_VALIDATED = 82;
		private const uint ID_NOT_REALLY_DOS = 0x4E444F53;  /* 'NDOS'  */
		private const uint ID_DOS_DISK = ('D' << 24) | ('O' << 16) | ('S' << 8);

		private readonly Dictionary<uint, MyLockInfo> locks = new Dictionary<uint, MyLockInfo>();

		private readonly Dictionary<uint, MyFileInfo> files = new Dictionary<uint, MyFileInfo>();

		private readonly Dictionary<int, MyDirCache> dircache = new Dictionary<int, MyDirCache>();

		public override void Reset()
		{
			volumeLinked = false;
			Cleanup();
		}

		public override void Init(ZorroConfiguration configuration)
		{
			uint baseAddress = configuration.BaseAddress;
			this.configuration = configuration;

			logger.LogTrace($"Configured {serial} @ {baseAddress:X8}");
			debugger.AddBreakpoint(0x00fffffe-unitNo*2, callback: (bp) => ProcessAmigaDOSAction(bp));
		}

		private void InsertVolume(Regs regs)
		{
			if (volumeLinked) return;

			LockDOSLists();

			// walk ExecBase->libList to find dos.library
			uint execBase = memory.UnsafeRead32(4);
			uint libListHead = execBase + 378; // libList.lh_Head
			uint node = memory.UnsafeRead32(libListHead);
			uint dosBase = 0;

			while (memory.UnsafeRead32(node) != 0)
			{
				uint namePtr = memory.UnsafeRead32(node + 10); // ln_Name pointer
				string libName = ReadCString(namePtr);
				if (libName == "dos.library")
				{
					dosBase = node;
					break;
				}
				node = memory.UnsafeRead32(node); // Next node
			}
			if (dosBase == 0)
			{ 
				logger.LogTrace("FAILED to find dos.library");
				return;
			}

			volumeLinked = true;
			deviceIsDead = false;

			//is our device already in the list? (snapshot restored)
			uint rootNode = memory.UnsafeRead32(dosBase + 34);          // dl_Root
			uint dosInfo = CPtr(memory.UnsafeRead32(rootNode + 24));    // rootNode->rn_Info
			uint devInfo = CPtr(memory.UnsafeRead32(dosInfo + 4));      // di_DevInfo

			while (devInfo != 0)
			{
				uint namePtr = CPtr(memory.UnsafeRead32(devInfo + 40));     // dol_Name

				if (memory.UnsafeRead32(devInfo + 4) == 2 &&                // DLT_VOLUME
					memory.UnsafeRead32(devInfo + 8) == regs.A[3] &&		// dol_Task == our port
					namePtr != 0 &&
					ReadDOSString(namePtr) == volumeName)
				{
					logger.LogTrace($"{serial} {volumeName} Volume Node already injected");
					UnlockDOSLists();
					myVolumeNodeBPTR = BPtr(devInfo);
					return;
				}

				devInfo = CPtr(memory.UnsafeRead32(devInfo));				// dol_Next
			}

			uint volMem = AllocMem(48, 0x10001);
			uint volNameMem = AllocMem((uint)volumeName.Length + 2, 0x10001);
			WriteDOSString(volNameMem, volumeName);

			memory.UnsafeWrite32(volMem + 0, 0);                // dol_Next (set below)
			memory.UnsafeWrite32(volMem + 4, 2);                // DLT_VOLUME
			memory.UnsafeWrite32(volMem + 8, regs.A[3]);        // dol_Task = handler's MsgPort
			memory.UnsafeWrite32(volMem + 12, 0);               // dol_Lock

			DateTime now = DateTime.Now;                        // local time, as AmigaDOS expects
			uint days = (uint)(now.Date - new DateTime(1978, 1, 1)).TotalDays;
			uint minutes = (uint)(now.Hour * 60 + now.Minute);
			uint ticks = (uint)(now.Second * 50 + now.Millisecond / 20);

			memory.UnsafeWrite32(volMem + 16, days);
			memory.UnsafeWrite32(volMem + 20, minutes);
			memory.UnsafeWrite32(volMem + 24, ticks);

			memory.UnsafeWrite32(volMem + 28, 0);					// dol_LockList
			memory.UnsafeWrite32(volMem + 32, ID_DOS_DISK);			// dol_DiskType
			memory.UnsafeWrite32(volMem + 40, BPtr(volNameMem));	// dol_Name

			myVolumeNodeBPTR = BPtr(volMem);

			uint devNode = CPtr(memory.UnsafeRead32(regs.A[4] + 28));
			memory.UnsafeWrite32(devNode + 8, regs.A[3]);

			//insert the node at the head of the dos device list
			uint headBPTR = memory.UnsafeRead32(dosInfo + 4);       // DosInfo->di_DevInfo
			memory.UnsafeWrite32(volMem + 0, headBPTR);             // node->Next = oldHead
			memory.UnsafeWrite32(dosInfo + 4, BPtr(volMem));		// Head = node

			logger.LogTrace($"{serial} {volumeName} Volume Node injected");

			UnlockDOSLists();
		}

		private bool ProcessAmigaDOSAction(BreakpointHitInfo bp)
		{
			var regs = cpu.GetRegs();

			InsertVolume(regs);

			//nb. while it _is_ a StandardPacket, there's sometimes a gap between the two structures
			//it holds because of BCPL alignment
			//packet is in d0
			//var std = new StandardPacket();
			//objectMapper.MapObject(std, regs.A[2]);

			uint link = memory.UnsafeRead32(regs.A[4]);
			if (link != regs.A[2])
			{
				logger.LogTrace($"LINK mismatch {link:X8} {regs.A[2]:X8}");
				//return back to emulation
				//regs.SR = memory.UnsafeRead16(regs.SSP); regs.SSP += 2;
				//regs.PC = memory.UnsafeRead32(regs.SSP); regs.SSP += 4;
				regs.PC = memory.UnsafeRead32(regs.SP); regs.SP += 4;
				cpu.SetRegs(regs);
				return false;
			}

			if (deviceIsDead)
			{
				logger.LogTrace("DEAD DEVICE - RECEIVE MSG IGNORED");
				DosFail(regs, 0);
				regs.PC = memory.UnsafeRead32(regs.SP); regs.SP += 4;
				cpu.SetRegs(regs);
				return false;
			}

			//dos packet is in A4
			var pkt = new DosPacket();
			objectMapper.Deserialize(regs.A[4], pkt);
			uint typ = memory.UnsafeRead32(regs.A[4] + 8);

			//sanity check the MapObject
			if (typ != pkt.dp_Type)
				throw new ArgumentException($"MAPPING packet type mismatch {typ} {pkt.dp_Type}");

			ProcessPacket(pkt, regs);

			//return back to emulation
			//regs.SR = memory.UnsafeRead16(regs.SSP); regs.SSP += 2;
			//regs.PC = memory.UnsafeRead32(regs.SSP); regs.SSP += 4;
			regs.PC = memory.UnsafeRead32(regs.SP); regs.SP += 4;
			cpu.SetRegs(regs);

			return false;
		}

		private bool ProcessPacket(DosPacket pkt, Regs regs)
		{ 
			//don't log the heartbeat pings
			if ((DOSAction)pkt.dp_Type != DOSAction.ACTION_INFO)
				logger.LogTrace($"{(DOSAction)pkt.dp_Type}");

			switch ((DOSAction)pkt.dp_Type)
			{
				case DOSAction.ACTION_INHIBIT:
					{
						logger.LogTrace($"INHIBIT {pkt.dp_Arg1}");
						return DosTrue(regs);
						
						//if (pkt.dp_Arg1 == 0)//uninhibit
						//{ 
						//	return DosTrue(regs);
						//	
						//}
						//else
						//{ 
						//	return DosFail(regs, ERROR_OBJECT_IN_USE);
						//}
					}

				case DOSAction.ACTION_DISK_INFO://aka ACTION_HANDLER_INFO
					{
						uint address = CPtr(pkt.dp_Arg1);//InfoData
						/*
						//the easy way
						public class InfoData
						{
							public LONG id_NumSoftErrors { get; set; }
							public LONG id_UnitNumber { get; set; }
							public LONG id_DiskState { get; set; }
							public LONG id_NumBlocks { get; set; }
							public LONG id_NumBlocksUsed { get; set; }
							public LONG id_BytesPerBlock { get; set; }
							public LONG id_DiskType { get; set; }
							public BPTR id_VolumeNode { get; set; }
							public LONG id_InUse { get; set; }
						}

						var t = new InfoData();
						t.id_NumSoftErrors = 0;
						t.id_UnitNumber = 0;
						t.id_DiskState = 2;
						t.id_NumBlocks = 0x40000000 / 512;
						t.id_NumBlocksUsed = 0;
						t.id_BytesPerBlock = 512;
						t.id_DiskType = 0x4D594653;
						t.id_VolumeNode = myVolumeNodeBPTR;
						t.id_InUse = 0;
						var c = ObjectWalk.Walk(t);
						logger.LogTrace(c);
						var w = ObjectWalk.Walk2(t);
						*/

						//the hard way
						memory.UnsafeWrite32(address, 0); address += 4;
						memory.UnsafeWrite32(address, unitNo); address += 4;
						memory.UnsafeWrite32(address, ID_VALIDATED); address += 4;
						memory.UnsafeWrite32(address, 0x40000000 / 512); address += 4;//1GB
						memory.UnsafeWrite32(address, 0x20000000 / 512); address += 4;//half used
						memory.UnsafeWrite32(address, 512); address += 4;//512 byte blocks
						memory.UnsafeWrite32(address, ID_DOS_DISK); address += 4;
						memory.UnsafeWrite32(address, myVolumeNodeBPTR); address += 4;
						memory.UnsafeWrite32(address, 0); address += 4;
						return DosTrue(regs);
					}

				case DOSAction.ACTION_INFO:
					{
						//logger.LogTrace($"{pkt.dp_Arg1:X8} {CPtr(pkt.dp_Arg2):X8}");

						uint address = CPtr(pkt.dp_Arg2);//InfoData
						memory.UnsafeWrite32(address, 0); address += 4;
						memory.UnsafeWrite32(address, unitNo); address += 4;
						memory.UnsafeWrite32(address, ID_VALIDATED); address += 4;
						memory.UnsafeWrite32(address, 0x40000000 / 512); address += 4;//1GB
						memory.UnsafeWrite32(address, 0x20000000 / 512); address += 4;//half used
						memory.UnsafeWrite32(address, 512); address += 4;//512 byte blocks
						memory.UnsafeWrite32(address, ID_DOS_DISK); address += 4;
						memory.UnsafeWrite32(address, myVolumeNodeBPTR); address += 4;
						memory.UnsafeWrite32(address, 0); address += 4;
						return DosTrue(regs);
					}

				case DOSAction.ACTION_LOCATE_OBJECT:
					{
						int mode = pkt.dp_Arg3;
						if (mode == -2)
							logger.LogTrace($"MODE SHARED_LOCK/ACCESS_READ");
						else if (mode == -1)
							logger.LogTrace("MODE EXCLUSIVE_LOCK/ACCESS_WRITE");
						else
						{
							logger.LogTrace("MODE UNKNOWN => ACCESS_READ");
							mode = -2;
						}

						string parentPath = string.Empty;
						var parent = LockFromBPtr(regs, pkt.dp_Arg1);
						if (parent != null)
							parentPath = parent.FullPath;

						string pathName = string.Empty;
						uint namePtr = CPtr(pkt.dp_Arg2);
						if (namePtr == 0)
						{
							logger.LogTrace($"LOCATE empty name");
						}
						else
						{
							pathName = ReadDOSString(namePtr);
							logger.LogTrace($"LOCATE '{parentPath}' '{pathName}'");
						}

						//SPECIAL CASE PATH NAMES '/' means go up one directory from parentPath
						//SPECIAL CASE PATH NAMES '//' means go up two directories from parentPath (etc)
						//SPECIAL CASE PATH NAMES ':' means relative to root directory

						//is the path name fully qualified? if so, ignore the parent path
						if (pathName.Contains(':'))
						{
							logger.LogTrace("FULLY QUALIFIED PATH");
							int j = pathName.LastIndexOf(':');
							pathName = pathName.Substring(j);
							parentPath = string.Empty;
						}

						string amigaPath = AmigaPathCombine(parentPath, pathName);
						if (amigaPath == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						//need to hand-normalise the path, so we can store it in the lock
						//in the CLI you can easily get to
						//cd 1/2/3/4
						//cd ///2/3//
						//and expect to arrive in directory 1/2
						amigaPath = UnwindExtraSlashes(amigaPath);
						if (amigaPath == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
						amigaPath = amigaPath.TrimEnd('/');

						string hostPath = MakeHostPath(amigaPath);
						if (hostPath == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						if (Path.Exists(hostPath))
						{
							uint mem = AllocMem(20, 0x10001);
							memory.UnsafeWrite32(mem, 0);
							memory.UnsafeWrite32(mem + 4, mem);
							memory.UnsafeWrite32(mem + 8, (uint)mode);
							memory.UnsafeWrite32(mem + 12, regs.A[3]);
							memory.UnsafeWrite32(mem + 16, myVolumeNodeBPTR);

							AddLock(new MyLockInfo { FullPath = amigaPath, Size = 0, LockKey = mem });

							memory.UnsafeWrite32(regs.A[4] + 12, BPtr(mem));
							memory.UnsafeWrite32(regs.A[4] + 16, 0);
							return true;
						}

						logger.LogTrace($"PATH DOES NOT EXIST {hostPath}");

						return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
					}

				case DOSAction.ACTION_COPY_DIR:
					{
						logger.LogTrace($"(AKA COPY_LOCK)");

						var parent = LockFromBPtr(regs, pkt.dp_Arg1, out var lok);
						if (parent == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						//create a new lock, same place
						uint mem = AllocMem(20, 0x10001);
						memory.UnsafeWrite32(mem, 0);
						memory.UnsafeWrite32(mem + 4, mem);
						memory.UnsafeWrite32(mem + 8, (uint)lok.fl_Access);
						memory.UnsafeWrite32(mem + 12, lok.fl_Task.Address);
						memory.UnsafeWrite32(mem + 16, lok.fl_Volume);

						AddLock(new MyLockInfo { FullPath = parent.FullPath, Size = parent.Size, LockKey = mem });

						memory.UnsafeWrite32(regs.A[4] + 12, BPtr(mem));
						memory.UnsafeWrite32(regs.A[4] + 16, 0);
						return true;
					}

				case DOSAction.ACTION_EXAMINE_OBJECT:
					{
						logger.LogTrace($"{CPtr(pkt.dp_Arg1):X8}");

						var parent = LockFromBPtr(regs, pkt.dp_Arg1, out var lok);
						if (parent == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						logger.LogTrace($"PATH \"{parent.FullPath}\" {parent.LockKey:X8}");
						string basePath = parent.FullPath;
						logger.LogTrace($"PATH {basePath}");

						if (basePath == "")
						{
							logger.LogTrace("NO PATH");
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
						}
						
						string hostPath = MakeHostPath(basePath);
						if (hostPath == null) return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						if (!Path.Exists(hostPath))
						{
							logger.LogTrace($"NO PATH HOST");
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
						}

						MyDirCache dircache = null;
						if (Directory.Exists(hostPath))
						{
							dircache = new MyDirCache(hostPath, logger);
							//overwrite any existing entry
							this.dircache[pkt.dp_Arg1] = dircache;
						}

						var dirEntry = new MyDirCache.MyDirEntry { AmigaName = basePath, IsDirectory = dircache != null };
						logger.LogTrace($"{dirEntry.AmigaName} {dirEntry.Size} {(dirEntry.IsDirectory ? 'D' : 'F')}");

						uint fib = CPtr(pkt.dp_Arg2);
						memory.UnsafeWrite32(fib + 4, (uint)(dirEntry.IsDirectory ? ST_USERDIR : ST_FILE));
						memory.UnsafeWrite32(fib + 120, (uint)(dirEntry.IsDirectory ? ST_USERDIR : ST_FILE));

						if (parent.FullPath.EndsWith(':'))
						{
							logger.LogTrace("IS ROOT");
							memory.UnsafeWrite32(fib + 4, ST_ROOT);
							memory.UnsafeWrite32(fib + 120, ST_ROOT);
						}

						memory.UnsafeWrite32(fib + 124, dirEntry.IsDirectory ? 0 : dirEntry.Size);
						memory.UnsafeWrite32(fib + 128, dirEntry.IsDirectory ? 0 : (dirEntry.Size + 511) / 512);

						memory.UnsafeWrite32(fib, (uint)lok.fl_Key);
						memory.UnsafeWrite32(fib + 116, 0);//rwed

						int days, minutes, ticks;
						DateTimeToAmiga(dirEntry.Stamp, out days, out minutes, out ticks);

						memory.UnsafeWrite32(fib + 132, (uint)days);
						memory.UnsafeWrite32(fib + 136, (uint)minutes);
						memory.UnsafeWrite32(fib + 140, (uint)ticks);

						string name = AmigaGetFileName(dirEntry.AmigaName);
						WriteDOSString(fib + 8, name, 107);

						memory.UnsafeWrite8(fib + 144, 0);//no comment

						return DosTrue(regs);
					}

				case DOSAction.ACTION_EXAMINE_NEXT:
					{
						logger.LogTrace($"{CPtr(pkt.dp_Arg1):X8}");

						var parent = LockFromBPtr(regs, pkt.dp_Arg1, out var lok);
						if (parent == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						if (dircache.TryGetValue(pkt.dp_Arg1, out var dircach2))
						{
							var dirEntry = dircach2.Next();
							if (dirEntry == null)
							{
								logger.LogTrace("NO MORE FILES");
								dircache.Remove(pkt.dp_Arg1);
								return DosFail(regs, DOSError.ERROR_NO_MORE_ENTRIES);
							}

							logger.LogTrace($"{dirEntry.AmigaName} {dirEntry.Size} {(dirEntry.IsDirectory ? 'D' : 'F')}");

							uint fib = CPtr(pkt.dp_Arg2);
							memory.UnsafeWrite32(fib + 4, (uint)(dirEntry.IsDirectory ? ST_USERDIR : ST_FILE));
							memory.UnsafeWrite32(fib + 120, (uint)(dirEntry.IsDirectory ? ST_USERDIR : ST_FILE));
							memory.UnsafeWrite32(fib + 124, dirEntry.IsDirectory ? 0 : dirEntry.Size);
							memory.UnsafeWrite32(fib + 128, dirEntry.IsDirectory ? 0 : (dirEntry.Size+511)/512);

							memory.UnsafeWrite32(fib, (uint)lok.fl_Key);
							memory.UnsafeWrite32(fib + 116, 0);//rwed

							int days, minutes, ticks;
							DateTimeToAmiga(dirEntry.Stamp, out days, out minutes, out ticks);

							memory.UnsafeWrite32(fib + 132, (uint)days); 
							memory.UnsafeWrite32(fib + 136, (uint)minutes);
							memory.UnsafeWrite32(fib + 140, (uint)ticks);

							string name = AmigaGetFileName(dirEntry.AmigaName);
							WriteDOSString(fib + 8, name, 107);

							memory.UnsafeWrite8(fib + 144, 0);//no comment

							return DosTrue(regs);
						}

						logger.LogTrace($"DIR CACHE NOT FOUND {CPtr(pkt.dp_Arg1):X8}");

						//no more files
						return DosFail(regs, DOSError.ERROR_NO_MORE_ENTRIES);
					}

				case DOSAction.ACTION_FREE_LOCK:
					{
						logger.LogTrace($"{CPtr(pkt.dp_Arg1):X8}");

						uint lockPtr = CPtr(pkt.dp_Arg1);

						if (locks.TryGetValue(lockPtr, out MyLockInfo @lock))
						{
							logger.LogTrace($"FREE LOCK {@lock} {@lock.FullPath}");
							if (@lock.Freed) logger.LogTrace($"DOUBLE FREE LOCK {@lock}");
							locks.Remove(lockPtr);
							WalkLocks();
						}
						else
						{
							logger.LogTrace($"WARNING: LOCK NOT FOUND {lockPtr:X8} (snapshot?)");
						}
						FreeMem(lockPtr, 20);

						return DosTrue(regs);
					}

				case DOSAction.ACTION_PARENT:
					{
						logger.LogTrace($"{CPtr(pkt.dp_Arg1):X8}");

						var child = LockFromBPtr(regs, pkt.dp_Arg1, out var lok);
						if (child == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						logger.LogTrace($"PARENT {child.FullPath} {AmigaParentPath(child.FullPath)}");

						string parentPath = AmigaParentPath(child.FullPath);
						if (parentPath != null)
						{ 
							uint mem = AllocMem(20, 0x10001);
							memory.UnsafeWrite32(mem, 0);
							memory.UnsafeWrite32(mem + 4, mem);
							memory.UnsafeWrite32(mem + 8, (uint)lok.fl_Access);
							memory.UnsafeWrite32(mem + 12, lok.fl_Task.Address);
							memory.UnsafeWrite32(mem + 16, lok.fl_Volume);

							AddLock(new MyLockInfo { FullPath = parentPath, Size = 0, LockKey = mem });

							memory.UnsafeWrite32(regs.A[4] + 12, BPtr(mem));
							memory.UnsafeWrite32(regs.A[4] + 16, 0);
							return true;
						}

						logger.LogTrace($"ROOT {child.FullPath}");
						return DosFail(regs, 0);//zero lock at root of file system
					}

				case DOSAction.ACTION_FINDINPUT:
				case DOSAction.ACTION_FINDOUTPUT:
				case DOSAction.ACTION_FINDUPDATE:
					{
						logger.LogTrace($"{CPtr(pkt.dp_Arg2):X8}");

						//Arg1 points to a FileHandle
						//Arg2 is the lock
						//Arg3 is the filename

						string amigaPath = "";

						{ 
						var parent = LockFromBPtr(regs, pkt.dp_Arg2);
						if (parent == null)
						{
							logger.LogTrace("NO LOCK SUPPLIED");
						}
						else
						{ 
							logger.LogTrace($"PATH \"{parent.FullPath}\" {parent.LockKey:X8}");
							amigaPath = parent.FullPath;
						}
						}

						uint bstrAddr = CPtr(pkt.dp_Arg3);
						if (bstrAddr == 0)
						{
							logger.LogTrace("ACTION_FINDINPUT empty name");
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
						}

						string pathName = ReadDOSString(bstrAddr);
						logger.LogTrace($"ACTION_FINDINPUT {pathName}");
						amigaPath = AmigaPathCombine(amigaPath, pathName);
						if (amigaPath == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						string hostPath = MakeHostPath(amigaPath);
						if (hostPath == null) return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						if (Path.Exists(hostPath))
						{
							logger.LogTrace("FOUND");

							var fi = new MyFileInfo();
							fi.amigaPath = amigaPath;
							fi.hostPath = hostPath;

							FileAccess access = FileAccess.Read;
							FileMode mode = FileMode.Open;
							if (pkt.dp_Type == (uint)DOSAction.ACTION_FINDINPUT) { mode = FileMode.Open; access = FileAccess.Read; }
							if (pkt.dp_Type == (uint)DOSAction.ACTION_FINDOUTPUT) { mode = FileMode.Create; access = FileAccess.ReadWrite; }
							if (pkt.dp_Type == (uint)DOSAction.ACTION_FINDUPDATE) { mode = FileMode.OpenOrCreate; access = FileAccess.ReadWrite; }

							try
							{
								fi.stream = File.Open(hostPath, mode, access, FileShare.Read);
								fi.id = UniqueFileId();
								AddFile(fi);

								//set fh_Pos/fh_End = -1
								uint address = CPtr(pkt.dp_Arg1);
								memory.UnsafeWrite32(address + 16, 0xffffffff);
								memory.UnsafeWrite32(address + 20, 0xffffffff);
								memory.UnsafeWrite32(address + 36, fi.id);

								return DosTrue(regs);
							}
							catch (UnauthorizedAccessException)
							{
								if (pkt.dp_Type == (uint)DOSAction.ACTION_FINDOUTPUT) return DosFail(regs, DOSError.ERROR_WRITE_PROTECTED);
								if (pkt.dp_Type == (uint)DOSAction.ACTION_FINDINPUT) return DosFail(regs, DOSError.ERROR_READ_PROTECTED);
								if (pkt.dp_Type == (uint)DOSAction.ACTION_FINDUPDATE) return DosFail(regs, DOSError.ERROR_WRITE_PROTECTED);
							}
							catch (Exception ex)
							{
								logger.LogTrace($"Exception: {ex}");
								return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
							}
						}
						else if (pkt.dp_Type == (uint)DOSAction.ACTION_FINDOUTPUT)
						{
							logger.LogTrace($"NEW {CPtr(pkt.dp_Arg1):X8}");
							var fi = new MyFileInfo();
							fi.amigaPath = amigaPath;
							fi.hostPath = hostPath;

							FileAccess access = FileAccess.ReadWrite;
							FileMode mode = FileMode.Create;

							try
							{ 
								fi.stream = File.Open(hostPath, mode, access, FileShare.Read);
								fi.id = UniqueFileId();
								AddFile(fi);

								//set fh_Pos/fh_End = -1
								uint address = CPtr(pkt.dp_Arg1);
								memory.UnsafeWrite32(address + 16, 0xffffffff);
								memory.UnsafeWrite32(address + 20, 0xffffffff);
								memory.UnsafeWrite32(address + 36, fi.id);

								return DosTrue(regs);
							}
							catch (UnauthorizedAccessException)
							{
								return DosFail(regs, DOSError.ERROR_WRITE_PROTECTED); 
							}
							catch (Exception ex)
							{
								logger.LogTrace($"Exception: {ex}");
								return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
							}
						}

						logger.LogTrace("NOT FOUND");
						return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
					}

				case DOSAction.ACTION_READ:
					{
						logger.LogTrace($"{pkt.dp_Arg1} {pkt.dp_Arg2:X8} {pkt.dp_Arg3}");
						if (!files.TryGetValue((uint)pkt.dp_Arg1, out var file))
						{
							logger.LogTrace("CAN'T FIND FILE");
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
						}
						var tmp = new byte[pkt.dp_Arg3];
						uint r = 0;
						try
						{ 
							r = (uint)file.stream.Read(tmp, 0, pkt.dp_Arg3);
						}
						catch (Exception ex)
						{
							logger.LogTrace($"{ex}");
							memory.UnsafeWrite32(regs.A[4] + 12, DOSTRUE);
							memory.UnsafeWrite32(regs.A[4] + 16, (uint)DOSError.ERROR_READ_PROTECTED);
							return false;
						}
						for (uint i = 0; i < r; i++)
							memory.UnsafeWrite8((uint)pkt.dp_Arg2 + i, tmp[i]);
						logger.LogTrace($"READ {r}");
						memory.UnsafeWrite32(regs.A[4] + 12, r);
						memory.UnsafeWrite32(regs.A[4] + 16, 0);
						return true;
					}

				case DOSAction.ACTION_WRITE:
					{
						logger.LogTrace($"{pkt.dp_Arg1} {pkt.dp_Arg2:X8} {pkt.dp_Arg3}");
						if (!files.TryGetValue((uint)pkt.dp_Arg1, out var file))
						{
							logger.LogTrace("CAN'T FIND FILE");
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
						}
						var tmp = new byte[pkt.dp_Arg3];
						for (uint i = 0; i < pkt.dp_Arg3; i++)
							tmp[i] = memory.UnsafeRead8((uint)pkt.dp_Arg2 + i);
						try
						{ 
							file.stream.Write(tmp, 0, pkt.dp_Arg3);
						}
						catch (Exception ex)
						{
							logger.LogTrace($"{ex}");
							memory.UnsafeWrite32(regs.A[4] + 12, DOSTRUE);
							memory.UnsafeWrite32(regs.A[4] + 16, (uint)DOSError.ERROR_WRITE_PROTECTED);
							return false;
						}
						memory.UnsafeWrite32(regs.A[4] + 12, (uint)pkt.dp_Arg3);
						memory.UnsafeWrite32(regs.A[4] + 16, 0);
						return true;
					}

				case DOSAction.ACTION_SEEK:
					{
						logger.LogTrace($"{pkt.dp_Arg1} off:{pkt.dp_Arg2} mode:{pkt.dp_Arg3}");
						if (!files.TryGetValue((uint)pkt.dp_Arg1, out var file))
						{
							logger.LogTrace("CAN'T FIND FILE");
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
						}

						var origin = pkt.dp_Arg3 == -1 ? SeekOrigin.Begin :
									(pkt.dp_Arg3 == 1 ? SeekOrigin.End : SeekOrigin.Current);

						long posn = 0;
						long length = 0;
						try
						{ 
							posn = file.stream.Seek(0, SeekOrigin.Current);
							length = file.stream.Length;
							file.stream.Seek(pkt.dp_Arg2, origin);

							if (file.stream.Seek(0, SeekOrigin.Current) > length)
							{
								//put the file pointer back where it was
								logger.LogTrace("SEEK PAST END");
								file.stream.Seek(posn, SeekOrigin.Begin);
								memory.UnsafeWrite32(regs.A[4] + 12, DOSTRUE);
								memory.UnsafeWrite32(regs.A[4] + 16, (uint)DOSError.ERROR_SEEK_ERROR);
								return false;
							}
						}
						catch (Exception ex)
						{
							logger.LogTrace("SEEK FAIL");
							logger.LogTrace($"{ex}");
							try
							{
								//put the file pointer back where it was
								file.stream.Seek(posn, SeekOrigin.Begin);
							}
							catch (Exception ex2)
							{
								logger.LogTrace($"{ex2}");
							}
							memory.UnsafeWrite32(regs.A[4] + 12, DOSTRUE);
							memory.UnsafeWrite32(regs.A[4] + 16, (uint)DOSError.ERROR_SEEK_ERROR);
							return false;

						}
						logger.LogTrace($"DOSTRUE {posn}");
						memory.UnsafeWrite32(regs.A[4] + 12, (uint)posn);
						memory.UnsafeWrite32(regs.A[4] + 16, 0);
						return true;
					}

				case DOSAction.ACTION_END:
					{
						logger.LogTrace($"{pkt.dp_Arg1}");
						if (!files.TryGetValue((uint)pkt.dp_Arg1, out var file))
						{
							logger.LogTrace("CAN'T FIND FILE");
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
						}
						try
						{ 
							file.stream.Close();
							file.stream.Dispose();
							files.Remove((uint)pkt.dp_Arg1);
							WalkFiles();
						}
						catch (Exception ex)
						{
							logger.LogTrace($"{ex}");
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
						}
						return DosTrue(regs);
					}

				case DOSAction.ACTION_DELETE_OBJECT:
					{
						logger.LogTrace($"{CPtr(pkt.dp_Arg1):X8}");

						var parent = LockFromBPtr(regs, pkt.dp_Arg1);
						if (parent == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						logger.LogTrace($"DELETE {parent.FullPath}");

						string filename = AmigaPathCombine(parent.FullPath, ReadDOSString(CPtr(pkt.dp_Arg2)));
						if (filename == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						string hostPath = MakeHostPath(filename);
						if (hostPath == null) return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND); 
						
						try
						{
							if (File.Exists(hostPath))
							{
								try
								{ 
									File.Delete(hostPath);
								}
								catch (IOException)
								{
									return DosFail(regs, DOSError.ERROR_OBJECT_IN_USE);
								}
							}
							else if (Directory.Exists(hostPath))
							{
								try
								{ 
									Directory.Delete(hostPath);
								}
								catch (IOException)
								{
									return DosFail(regs, DOSError.ERROR_DIRECTORY_NOT_EMPTY);
								}
							}
							else
							{
								return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
							}
							return DosTrue(regs);
						}
						catch (UnauthorizedAccessException)
						{
							return DosFail(regs, DOSError.ERROR_DELETE_PROTECTED);
						}
						catch (Exception ex)
						{
							logger.LogTrace($"Exception: {ex}");
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
						}
					}

				case DOSAction.ACTION_CREATE_DIR:
					{
						logger.LogTrace($"{CPtr(pkt.dp_Arg1):X8}");

						var parent = LockFromBPtr(regs, pkt.dp_Arg1, out var lok);
						if (parent == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						logger.LogTrace($"CREATE DIR {parent.FullPath}");

						string filename = AmigaPathCombine(parent.FullPath, ReadDOSString(CPtr(pkt.dp_Arg2)));
						if (filename == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						string hostPath = MakeHostPath(filename);
						if (hostPath == null) return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						try
						{
							if (Path.Exists(hostPath))
								return DosFail(regs, DOSError.ERROR_OBJECT_EXISTS);

							Directory.CreateDirectory(hostPath);

							uint mem = AllocMem(20, 0x10001);
							memory.UnsafeWrite32(mem, 0);
							memory.UnsafeWrite32(mem + 4, mem);//(uint)lok.fl_Key);
							memory.UnsafeWrite32(mem + 8, (uint)lok.fl_Access);
							memory.UnsafeWrite32(mem + 12, lok.fl_Task.Address);
							memory.UnsafeWrite32(mem + 16, lok.fl_Volume);

							AddLock(new MyLockInfo { FullPath = filename, Size = 0, LockKey = mem });

							memory.UnsafeWrite32(regs.A[4] + 12, BPtr(mem));
							memory.UnsafeWrite32(regs.A[4] + 16, 0);
							return true;							
						}
						catch (UnauthorizedAccessException)
						{
							return DosFail(regs, DOSError.ERROR_WRITE_PROTECTED);
						}
						catch (Exception ex)
						{
							logger.LogTrace($"Exception: {ex}");
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
						}
					}

				case DOSAction.ACTION_RENAME_OBJECT:
					{
						logger.LogTrace($"{CPtr(pkt.dp_Arg1):X8}");

						var parent = LockFromBPtr(regs, pkt.dp_Arg1);
						if (parent == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						string filename = AmigaPathCombine(parent.FullPath, ReadDOSString(CPtr(pkt.dp_Arg2)));
						if (filename == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						var parentTo = LockFromBPtr(regs, pkt.dp_Arg3);
						if (parentTo == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						string dstFilename = AmigaPathCombine(parentTo.FullPath, ReadDOSString(CPtr(pkt.dp_Arg4)));
						if (dstFilename == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						string from = MakeHostPath(filename);
						if (from == null) return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						string to = MakeHostPath(dstFilename);
						if (to == null) return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						try
						{
							if (File.Exists(from))
								File.Move(from, to);
							else if (Directory.Exists(from))
								Directory.Move(from, to);
							else
								return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
							return DosTrue(regs);
						}
						catch (UnauthorizedAccessException)
						{
							return DosFail(regs, DOSError.ERROR_WRITE_PROTECTED);
						}
						catch (Exception ex)
						{
							logger.LogTrace($"Exception: {ex}");
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
						}
					}

				case DOSAction.ACTION_SAME_LOCK:
					var lock1 = LockFromBPtr(regs, pkt.dp_Arg1);
					var lock2 = LockFromBPtr(regs, pkt.dp_Arg2);
					if (lock1 == null || lock2 == null)
						return DosFail(regs, DOSError.ERROR_INVALID_LOCK);
					if (AmigaPathsDiffer(lock1.FullPath, lock2.FullPath))
						return DosFail(regs, 0);
					return DosTrue(regs);

				case DOSAction.ACTION_SET_PROTECT:
					return DosTrue(regs);

				case DOSAction.ACTION_SET_COMMENT:
					return DosTrue(regs);

				case DOSAction.ACTION_SET_DATE:
					{ 
						var parent = LockFromBPtr(regs, pkt.dp_Arg2, out var lok);
						if (parent == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						string filename = AmigaPathCombine(parent.FullPath, ReadDOSString(CPtr(pkt.dp_Arg3)));
						if (filename == null)
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						string hostPath = MakeHostPath(filename);
						if (hostPath == null) return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

						uint datePtr = (uint)pkt.dp_Arg4;
						int days = (int)memory.UnsafeRead32(datePtr);
						int mins = (int)memory.UnsafeRead32(datePtr + 4);
						int tick = (int)memory.UnsafeRead32(datePtr + 8);

						var time = AmigaToDateTime(days, mins, tick);

						try
						{
							if (Directory.Exists(hostPath))
							{ 
								Directory.SetCreationTime(hostPath, time);
								Directory.SetLastWriteTime(hostPath, time);
								Directory.SetLastAccessTime(hostPath, time);
							}
							else if (Path.Exists(hostPath))
							{
								File.SetCreationTime(hostPath, time);
								File.SetLastWriteTime(hostPath, time);
								File.SetLastAccessTime(hostPath, time);
							}
							else
							{
								return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
							}

							return DosTrue(regs);
						}
						catch (UnauthorizedAccessException)
						{
							logger.LogTrace("WRITE PROTECTED");
							return DosFail(regs, DOSError.ERROR_WRITE_PROTECTED);
						}
						catch (Exception ex)
						{
							logger.LogTrace($"Exception: {ex}");
							return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);
						}
					}

				case DOSAction.ACTION_RENAME_DISK:
					{ 
					string name = ReadDOSString(CPtr(pkt.dp_Arg1));
					if (name.Length > 30)
						return DosFail(regs, DOSError.ERROR_INVALID_COMPONENT_NAME);

					uint nameMem = AllocMem((uint)name.Length+2, 0x10001);
					WriteDOSString(nameMem, name);

					uint oldName = memory.UnsafeRead32((myVolumeNodeBPTR<<2)+40)<<2;
					uint size = memory.UnsafeRead8(oldName);
					memory.UnsafeWrite32((myVolumeNodeBPTR<<2)+40, BPtr(nameMem));

					//todo: race condition
					FreeMem(oldName, size);

					//update this device's volume name
					volumeName = name;

					return DosTrue(regs);
					}

				case DOSAction.ACTION_PARENT_FH:
					{
					if (!files.TryGetValue((uint)pkt.dp_Arg1, out var parent))
						return DosFail(regs, DOSError.ERROR_OBJECT_NOT_FOUND);

					string parentPath = AmigaParentPath(parent.amigaPath);
					if (parentPath == null)
						return DosFail(regs, 0);//already at root

					int j = parentPath.LastIndexOf(':');
					if (j != -1)
						parentPath = parentPath.Substring(j);

					//create a new lock, parent path place
					uint mem = AllocMem(20, 0x10001);
					memory.UnsafeWrite32(mem, 0);
					memory.UnsafeWrite32(mem + 4, mem);
					memory.UnsafeWrite32(mem + 8, SHARED_LOCK);
					memory.UnsafeWrite32(mem + 12, regs.A[3]);
					memory.UnsafeWrite32(mem + 16, myVolumeNodeBPTR);

					AddLock(new MyLockInfo { FullPath = parentPath, Size = 0, LockKey = mem });

					logger.LogTrace($"LOCK '{parentPath}'");
					memory.UnsafeWrite32(regs.A[4] + 12, BPtr(mem));
					memory.UnsafeWrite32(regs.A[4] + 16, 0);
					return true;
					}

				case DOSAction.ACTION_FLUSH:
				case DOSAction.ACTION_MORE_CACHE:
				case DOSAction.ACTION_IS_FILESYSTEM:
				case DOSAction.ACTION_NIL:
					return DosTrue(regs);

				case DOSAction.ACTION_DIE:
					Cleanup();
					return DosTrue(regs);

				case > DOSAction.ACTION_MAXIMUM_KNOWN:
					logger.LogTrace($"ACTION_IGNORED** {pkt.dp_Type} {pkt.dp_Type:X8} {CPtr(pkt.dp_Type):X8}");

					//possible mapping for first message
					//var f = new FileSysStartupMsg();
					//objectMapper.Deserialize(regs.A[4], f);

					return false;

				case > DOSAction.ACTION_MAXIMUM_HANDLED and <= DOSAction.ACTION_MAXIMUM_KNOWN:
				default:
					logger.LogTrace($"UNHANDLED** {pkt.dp_Type:X8} {CPtr(pkt.dp_Type):X8}");
					return DosFail(regs, DOSError.ERROR_ACTION_NOT_KNOWN);
			}
		}

		private bool DosFail(Regs regs, DOSError code)
		{
			if (code != 0) logger.LogTrace($"DOSFAIL {code}");
			else logger.LogTrace("DOSFAIL LOCK 0");
			memory.UnsafeWrite32(regs.A[4] + 12, DOSFAIL);
			memory.UnsafeWrite32(regs.A[4] + 16, (uint)code);
			return false;
		}

		private bool DosTrue(Regs regs)
		{
			logger.LogTrace("DOSTRUE");
			memory.UnsafeWrite32(regs.A[4] + 12, DOSTRUE);
			memory.UnsafeWrite32(regs.A[4] + 16, 0);
			return true;
		}

		private uint BPtr(uint mem) { return mem >> 2; }
		private uint CPtr(uint mem) { return mem << 2; }
		private uint CPtr(int mem) { return (uint)mem << 2; }

		private void Cleanup()
		{
			//close all open files
			foreach (var file in files.Values)
			{
				try
				{
					file.stream.Close();
					file.stream.Dispose();
				}
				catch { /* ignore any errors */ }
			}
			files.Clear();

			dircache.Clear();
			dirStore.Clear();
			locks.Clear();

			deviceIsDead = true;
		}

		private readonly string[] bad3 = { "CON", "PRN", "AUX", "NUL" };
		private readonly string[] bad4 = { "COM", "LPT" };

		private string AmigaPathCombine(string root, string fragment)
		{
			logger.LogTrace($"PATH COMBINE '{root}' '{fragment}'");

			//disallow . and ..
			var bits = fragment.Split('/', StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
			if (bits.Any(x => x == "." || x == "..")) return null;

			//special filenames on Windows
			if (OperatingSystem.IsWindows())
			{
				foreach (var bit in bits)
				{ 
					var winBit = bit.Split([':','.'], 1)[0].ToUpper();
					if (bad3.Contains(winBit)) return null;
					if (winBit.Length == 4 && bad4.Contains(winBit.Substring(0, 3)) && char.IsAsciiDigit(winBit[3])) return null;
				}
			}

			if (root == string.Empty) return fragment;
			if (root.EndsWith(':'))
				return root + fragment;
			if (fragment == string.Empty) return root;
			return root + '/' + fragment;
		}

		private string AmigaParentPath(string path)
		{
			if (path.EndsWith(':'))
				return null;

			int i;
			i = path.LastIndexOf('/');
			if (i != -1)
				return path.Substring(0, i);
			i = path.LastIndexOf(':');
			if (i != -1)
				return path.Substring(0, i + 1);

			logger.LogTrace($"NO PARENT OF {path}");
			return null;
		}

		private string AmigaGetFileName(string path)
		{
			int j = path.LastIndexOf('/');
			if (j != -1) path = path.Substring(j + 1);
			j = path.LastIndexOf(':');
			if (j != -1) path = path.Substring(j + 1);
			return path;
		}

		private bool AmigaPathsDiffer(string path1, string path2)
		{
			int j = path1.LastIndexOf(':');
			if (j != -1) path1 = path1.Substring(j + 1);
			j = path2.LastIndexOf(':');
			if (j != -1) path2 = path2.Substring(j + 1);
			return !string.Equals(path1, path2, StringComparison.OrdinalIgnoreCase);
		}

		private MyLockInfo LockFromBPtr(Regs regs, int arg)
		{
			return LockFromBPtr(regs, arg, out _);
		}

		private MyLockInfo LockFromBPtr(Regs regs, int arg, out FileLock @lock)
		{
			@lock = new FileLock();
			if (arg == 0)
			{
				logger.LogTrace("LOCK 0");
				return null;
			}

			objectMapper.Deserialize(CPtr(arg), @lock);

			if (locks.TryGetValue((uint)@lock.fl_Key, out var parent))
				return parent;

			logger.LogTrace($"LOCK NOT FOUND {CPtr(arg):X8} {@lock.fl_Key:X8}");
			return null;
		}

		private void AddLock(MyLockInfo info)
		{
			locks.Add(info.LockKey, info);
			WalkLocks();
			WalkFiles();
		}

		private void WalkLocks()
		{
			logger.LogTrace($"WALK LOCKS {locks.Count}");
			foreach (var @lock in locks)
				logger.LogTrace($"{@lock.Key:X8} {@lock.Value}");
		}

		private void AddFile(MyFileInfo info)
		{
			files.Add(info.id, info);
			WalkFiles();
		}

		private void WalkFiles()
		{
			logger.LogTrace($"WALK FILES {files.Count}");
			foreach (var file in files)
				logger.LogTrace($"{file.Key:X8} {file.Value.amigaPath} {file.Value.hostPath}");
		}

		private uint uniqueFileId = 1;
		private uint UniqueFileId()
		{
			return uniqueFileId++;
		}

		private void LockDOSLists()
		{
			Forbid();
		}

		private void UnlockDOSLists()
		{
			Permit();
		}

		//todo: should examine DOS library version, if it's >= 36, this should be
		//AttemptLockDosList() / LockDosList() LDF_WRITE
		//MakeDosEntry()
		//AddDosEntry()
		//UnLockDosList()
		private void Forbid()
		{
			CallExec(-132, string.Empty);
		}

		private void Permit()
		{
			CallExec(-138, string.Empty);
		}

		private uint AllocMem(uint size, uint flags)
		{
			//D0,D1
			var regs = @$"
							move.l  #{size},d0
							move.l  #{flags},d1";

			return CallExec(-198, regs);
		}

		private uint FreeMem(uint ptr, uint size)
		{
			//A1, D0
			var regs = @$"
							move.l  #{ptr},a1
							move.l  #{size},d0";

			return CallExec(-210, regs);
		}

		private string ReadDOSString(uint namePtr)
		{
			var sb = new StringBuilder();
			byte l = memory.UnsafeRead8(namePtr++);
			while (l-- != 0)
			{
				byte b = memory.UnsafeRead8(namePtr++);
				sb.Append((char)b);
			}
			return sb.ToString();
		}

		private string ReadCString(uint namePtr)
		{
			var sb = new StringBuilder();
			for (;;)
			{
				byte b = memory.UnsafeRead8(namePtr++);
				if (b == 0) break;
				sb.Append((char)b);
			}
			return sb.ToString();
		}

		private void WriteDOSString(uint address, string str, int maxLength = 253)
		{
			int length = Math.Min(str.Length, maxLength);
			memory.UnsafeWrite8(address++, (byte)length);
			for (int i = 0; i < length; i++)
				memory.UnsafeWrite8(address++, (byte)str[i]);
			memory.UnsafeWrite8(address++,0);
		}

		private void WriteCString(uint address, string str)
		{
			for (int i = 0; i < str.Length; i++)
				memory.UnsafeWrite8(address++, (byte)str[i]);
			memory.UnsafeWrite8(address++, 0);
		}

		// Amiga file date epoch January 1, 1978
		private static readonly DateTime AmigaEpoch = new DateTime(1978, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

		public static DateTime AmigaToDateTime(int days, int minute, int tick)
		{
			return AmigaEpoch.AddDays(days).AddMinutes(minute).AddMilliseconds(tick * 20.0);
		}

		public static void DateTimeToAmiga(DateTime dateTime, out int days, out int minute, out int tick)
		{
			var span = dateTime - AmigaEpoch;

			if (span < TimeSpan.Zero)
			{
				days = minute = tick = 0;
				return;
			}

			days = span.Days;
			minute = (span.Hours * 60) + span.Minutes;
			// 1 Amiga tick = 20 ms = 200,000 .NET ticks (TimeSpan.TicksPerMillisecond * 20)
			tick = (int)(((span.Seconds * 1000L) + span.Milliseconds) / 20L);
		}

		private readonly Dictionary<string, Assembly> asmCache = new Dictionary<string, Assembly>();

		//assuming this is extremely unsafe (interrupts, locks etc), but here we go
		//we're inside a call to the expansion ROM from dos.library, so it can't be that bad
		private uint CallExec(int lvo, string parms)
		{
			string asm =
				$@"
					move.l #0,-(sp)
					move.l  $4,a6
				"
					+ parms +
				$@"
					jmp {lvo}(a6)
				";

			if (!asmCache.TryGetValue(asm, out Assembly r))
			{
				r = assembler.Assemble(asm);
				asmCache.Add(asm, r);
			}

			//logger.LogTrace($"EXEC {lvo}");
			//2f3c 0000 0000
			//2c78 0004
			//4eee {lvo}

			//7014 moveq #20,d0
			//223c 0001 0001 move.l #65537,d1
			//227c 4003 1c70 move.l #1073945712,a1

			//half-way through our 64KB memory bank
			uint baseAddress = configuration.BaseAddress + 32768;
			uint i = baseAddress;
			if (r.Program == null || r.Program.Length > 0x20)
				throw new ArgumentOutOfRangeException("Program too long");

			foreach (var b in r.Program)
			{
				memory.UnsafeWrite16(i, b);
				i += 2;
			}

			var regs = new Regs();

			cpu.GetRegs(regs);

			var saved = regs.Clone();

			cpu.SetPC(baseAddress);
			do
			{
				cpu.Emulate();
				cpu.GetRegs(regs);
			} while (regs.PC != 0);

			uint rv = regs.D[0];

			cpu.SetRegs(saved);

			//logger.LogTrace("EXEC DONE");

			return rv;
		}
	}
}
