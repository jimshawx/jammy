using Jammy.Core.Interface.Interfaces;
using Jammy.Core.Persistence;
using Jammy.Core.Types;
using Jammy.Core.Types.Enums;
using Jammy.Core.Types.Types;
using Jammy.Extensions.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;

/*
	Copyright 2020-2025 James Shaw. All Rights Reserved.
*/

namespace Jammy.Core.Floppy
{
	[Flags]
	public enum PRB : byte
	{
		DSKSTEP = 1,
		DSKDIREC = 2,
		DSKSIDE = 4,
		DSKSEL0 = 8,
		DSKSEL1 = 16,
		DSKSEL2 = 32,
		DSKSEL3 = 64,
		DSKMOTOR = 128
	}

	[Flags]
	public enum PRA : byte
	{
		DSKCHANGE = 4,
		DSKPROT = 8,
		DSKTRACK0 = 16,
		DSKRDY = 32,

		MASK = DSKCHANGE|DSKPROT|DSKTRACK0|DSKRDY
	}

	public sealed class DiskDrives : IDiskDrives, IDebugKeys
	{
		//300rpm = 5Hz = 0.2s = @7.09MHz, that's 1_418_000
		private const int INDEX_INTERRUPT_RATE = 1_418_759/2;//cpu tick rate / 200 (/ 2 because this is called per chipset clock tick)

		private IChipRAM chipRAM;
		private ICIABEven ciab;

		private readonly IInterrupt interrupt;
		private readonly IDriveLights driveLights;
		private readonly IChipsetClock clock;
		private readonly IDiskLoader diskLoader;
		private IDMA dma;
		private readonly ILogger logger;
		private readonly EmulationSettings settings;

		//HRM pp241

		private readonly Drive[] drive;

		private int diskInterruptPending = -1;

		private bool verbose = false;
		private bool verboseRegs = false;

		public void DebugKeyUp(int obj) { }
		public void DebugKeyDown(int obj)
		{
			if (obj == (int)VK.VK_F3)
				verbose ^= true;
		}

		public DiskDrives(IInterrupt interrupt, IDriveLights driveLights, IChipsetClock clock,
			IDiskLoader diskLoader, ILogger<DiskDrives> logger, IOptions<EmulationSettings> settings)
		{
			this.interrupt = interrupt;
			this.driveLights = driveLights;
			this.clock = clock;
			this.diskLoader = diskLoader;
			this.logger = logger;
			this.settings = settings.Value;

			//http://amigamuseum.emu-france.info/Fichiers/ADF/-%20Workbench/
			var disks = new IDisk[4];
			if (!string.IsNullOrEmpty(settings.Value.DF0)) disks[0] = diskLoader.DiskRead(settings.Value.DF0);
			if (!string.IsNullOrEmpty(settings.Value.DF1)) disks[1] = diskLoader.DiskRead(settings.Value.DF1);
			if (!string.IsNullOrEmpty(settings.Value.DF2)) disks[2] = diskLoader.DiskRead(settings.Value.DF2);
			if (!string.IsNullOrEmpty(settings.Value.DF3)) disks[3] = diskLoader.DiskRead(settings.Value.DF3);

			drive = new Drive[4];
			for (int i = 0; i < 4; i++)
				drive[i] = new Drive();

			trackCache = new TrackCache[4];
			for (int i = 0; i < 4; i++)
				trackCache[i] = new TrackCache(drive[i], verbose, logger);

			drive[0].DSKSEL = PRB.DSKSEL0;
			drive[1].DSKSEL = PRB.DSKSEL1;
			drive[2].DSKSEL = PRB.DSKSEL2;
			drive[3].DSKSEL = PRB.DSKSEL3;

			for (int i = 0; i < 4; i++)
			{
				drive[i].attached = false;

				drive[i].disk = disks[i];
				if (drive[i].disk != null)
					drive[i].diskinserted = true;
			}

			drive[0].attached = true;

			if (settings.Value.FloppyCount > 1 && settings.Value.FloppyCount <= 4)
			{
				for (int i = 0; i < settings.Value.FloppyCount; i++)
					drive[i].attached = true;
			}
		}

		public void Init(IDMA dma, ICIABEven ciab, IChipRAM chipRAM)
		{
			this.dma = dma;
			this.ciab = ciab;
			this.chipRAM = chipRAM;
		}

		public enum DriveState
		{
			Track0NotReached = 8,
			Track0Reached = 7,
			DiskReady = 6,

			Idle = 0
		}

		private const int stateCycles = 10;

		private long trackStart;

		public void Emulate()
		{
			for (int i = 0; i < drive.Length; i++)
			{
				if (!drive[i].attached) continue;

				if (drive[i].motor)
				{
					if (drive[i].diskinserted)
					{
						drive[i].trackBitsTime += 12688 * 8;
						if (drive[i].trackBitsTime >= INDEX_INTERRUPT_RATE)
						{
							drive[i].trackBitsTime -= INDEX_INTERRUPT_RATE;

							if (settings.FloppySpeed == FloppySpeed.CycleExact)
								clockDrive(i);

							//while the motor is running, the disk generates an INDEX signal each revolution.
							//this signal is attached to the FLG interrupt pin on CIAB
							drive[i].trackBitIndex++;
							if (drive[i].trackBitIndex == 12688 * 8)
							{
								if (verbose)
									logger.LogTrace($"*** FLG {clock.Delta("FLG")}");
								drive[i].trackBitIndex = 0;
								ciab.FlagInterrupt();
								trackStart = clock.Tick;
								//get the next version of this track
								if (settings.FloppySpeed == FloppySpeed.CycleExact)
									trackCache[i].PrimeTrackData(true);
							}
						}
					}
				}
			}

			const int DMA_START = 1;
			switch (clock.HorizontalPos)
			{
				case DMA_START + 0x06: DoDMA(); break;
				case DMA_START + 0x08: DoDMA(); break;
				case DMA_START + 0x0A: DoDMA(); break;
			}

			if (diskInterruptPending >= 0)
			{
				diskInterruptPending--;
				if (diskInterruptPending < 0)
					DoDSKBLK();
			}
		}

		private void DoDSKBLK()
		{
			interrupt.AssertInterrupt(Types.Interrupt.DSKBLK);
			if (verbose)
				logger.LogTrace($"DSKBLK {clock.Delta("DF")}");
			diskInterruptPending = -1;
			runningDMA = DiskTransferState.Idle;
		}

		[Persist]
		private ulong dmaFifo;
		[Persist]
		private int dmaFifoValid;

		[Persist]
		private ushort dmaBits;
		[Persist]
		private int dmaBitCount;

		[Persist]
		private bool runningFifo;

		private List<Tuple<ushort, uint>> dmalog = new List<Tuple<ushort, uint>>();

		private void clearFifo()
		{
			dmalog.Clear();
			runningFifo = false;
			dmaBitCount = 0;
			dmaBits = 0;
			dmaFifoValid = 0;
		}

		private void clockFifo()
		{
			//insert the new bits into the fifo
			dmaFifo = (dmaFifo << 16) | dmaBits;
			//shuffle the fifo valid bits and mark the new bits as valid
			dmaFifoValid = (dmaFifoValid<<1)|1;
			if (synced && dmaFifoValid > 7 && dma.IsDMAEnabled(DMA.DSKEN))
			{ 
				if (verbose)
					logger.LogTrace($"FIFO overflow dma:{runningDMA} fifo:{runningFifo}");
			}
			dmaFifoValid &= 7;
		}

		private void clockDrive(int i)
		{
			//trackBitIndex contains the bit number in the track cache that we're going to clock out

			if (SelectedDrive() == i)
			{
				dmaBits <<= 1;
				int trackByte = drive[i].trackBitIndex>>3;
				int trackBit  = 7-(drive[i].trackBitIndex&7);
				dmaBits |= (ushort)((trackCache[i].GetByte(trackByte)>>trackBit)&1);
				dmaBitCount = (dmaBitCount + 1) & 15;

				//DSKBYTR
				if ((dmaBitCount & 7)==0) { dskbytr &= 0xff00; dskbytr |= (uint)(dmaBits & 0xff); }

				if (dmaBitCount == 0 && runningFifo) clockFifo();

				if (dmaBits == dsksync)
				{
					interrupt.AssertInterrupt(Types.Interrupt.DSKSYNC);
					if (!synced)
					{
						if (verbose)
							logger.LogTrace($"SYNC {clock.Delta("DF")}");

						synced =  true;
						clearFifo();
						runningFifo = true;
					}
				}
			}
		}

		public void Reset()
		{
			for (int i = 0; i < 4; i++)
			{
				drive[i].Reset();
				trackCache[i].Reset();
			}
			diskInterruptPending = -1;
			runningDMA = DiskTransferState.Idle;
			adkcon = 0;
			upcomingDiskDMA = -1;
			pra = PRA.MASK;
		}

		public ushort Read(uint insaddr, uint address)
		{
			uint value=0;

			switch (address)
			{
				case ChipRegs.DSKDATR: logger.LogTrace("R DSKDATR not fully implemented"); value = dskdat; break;
				case ChipRegs.DSKBYTR: logger.LogTrace("R DSKBYTR not fully implemented"); value = dskbytr; dskbytr &= 0x7fff; break;
				case ChipRegs.ADKCONR: value = adkcon&0x7f00; break;
			}

			if (verbose)
				logger.LogTrace($"R {ChipRegs.Name(address)} {value:X4} @{insaddr:X8}");

			return (ushort)value;
		}

		public uint DebugChipsetRead(uint address, Size size)
		{
			uint value = 0;

			switch (address)
			{
				case ChipRegs.DSKSYNC: value = dsksync; break;
				case ChipRegs.DSKDATR: value = dskdat; break;
				case ChipRegs.DSKBYTR: value = dskbytr; break;
				case ChipRegs.DSKPTH: value = dskpt >> 16; break;
				case ChipRegs.DSKPTL: value = dskpt & 0xffff; break;
				case ChipRegs.DSKLEN: value = dsklen; break;
				case ChipRegs.DSKDAT: value = dskdat; break;
				case ChipRegs.ADKCONR: value = adkcon & 0x7f00; break;
			}

			return (ushort)value;
		}

		private uint dsksync;
		private uint dskbytr;
		private uint dskpt;
		private uint dsklen;
		private uint dskdat;
		private uint adkcon;

		private readonly TrackCache[] trackCache;

		private class TrackCache
		{
			private Memory<byte> mfmBuffer = Memory<byte>.Empty;

			[Persist]
			private string mfmData {

				get { return PersistenceManager.Pack(mfmBuffer.ToArray()); }
				set { mfmBuffer = PersistenceManager.Unpack(value).AsMemory();	}
			}

			[Persist]
			private uint lastTrack = uint.MaxValue;
			[Persist]
			private uint lastSide = uint.MaxValue;

			private Drive drive;
			private readonly bool verbose;
			private readonly ILogger logger;

			public TrackCache(Drive drive, bool verbose, ILogger logger)
			{
				this.drive = drive;
				this.verbose = verbose;
				this.logger = logger;
			}

			public void PrimeTrackData(bool force = false)
			{
				if (lastTrack != drive.track || lastSide != drive.side || force)
				{
					if (verbose)
						logger.LogTrace($"RELOAD T:{drive.track} S:{drive.side}");
					if (drive.disk == null)
					{
						mfmBuffer = Memory<byte>.Empty;
						return;
					}
					//buffer 2 revolutions worth of data
					byte[] mfm0 = drive.disk.GetTrack(drive.track, drive.side);
					byte[] mfm1 = drive.disk.GetTrack(drive.track, drive.side);

					lastTrack = drive.track;
					lastSide = drive.side;

					mfmBuffer = mfm0.Concat(mfm1).ToArray();
				}
			}

			public void ConsumeTrackData(uint words)
			{
				if (drive.track != lastTrack || drive.side != lastSide)
				{ 
					logger.LogTrace($"Track/Side changed during disk DMA T:{lastTrack}->{drive.track} S:{lastSide}->{drive.side}");
					PrimeTrackData(true);
					return;
				}

				mfmBuffer = mfmBuffer[(int)(words*2)..];

				//if the buffer is getting small, pull in another revolution
				if (mfmBuffer.Length < 0x3fff)
				{
					byte[] mfm = drive.disk.GetTrack(drive.track, drive.side);
					mfmBuffer = mfmBuffer.ToArray().Concat(mfm).ToArray();
				}
			}

			public ushort[] GetBuffer()
			{
				return mfmBuffer.ToArray().AsUWord().ToArray();
			}

			public byte GetByte(int i)
			{
				return mfmBuffer.Span[i];
			}

			public ushort NextWord()
			{
				ushort w = mfmBuffer.FirstUWord();
				ConsumeTrackData(1);
				return w;
			}

			public void Reset()
			{
				mfmBuffer = Array.Empty<byte>();
				lastTrack = uint.MaxValue;
				lastSide = uint.MaxValue;
			}

			public void Save(JArray jobj, string id)
			{
				var jo = PersistenceManager.ToJObject(this, id);
				jobj.Add(jo);
			}

			public void Load(JObject obj)
			{
				PersistenceManager.FromJObject(this, obj);
			}
		}

		private enum DiskTransferState
		{
			Idle,
			Reading,
			Writing
		}

		private int upcomingDiskDMA = -1;
		[Persist]
		private DiskTransferState runningDMA;
		[Persist]
		private bool synced = false;
		private uint dmaReqStart = 0;

		public void Write(uint insaddr, uint address, ushort value)
		{
			//logger.LogTrace($"W {ChipRegs.Name(address)} {value:X4} @{insaddr:X8}");

			switch (address)
			{
				case ChipRegs.DSKSYNC:
					dsksync = value;
					//logger.LogTrace($"DSKSYNC {dsksync:X4}");
					break;
				case ChipRegs.DSKPTH:
					dskpt = (dskpt & 0x0000ffff) | ((uint)(value & 0x1f) << 16);
					break;
				case ChipRegs.DSKPTL:
					dskpt = (dskpt & 0xffff0000) | (uint)(value & 0xfffe);
					break;
				case ChipRegs.DSKLEN:
					dsklen = value;
					StartDiskTransfer(insaddr);
					break;
				case ChipRegs.DSKDAT:
					logger.LogTrace("W DSKDAT not implemented");
					dskdat = value;
					break;
				case ChipRegs.ADKCON:
					if ((value & 0x8000) != 0)
						adkcon  |= (ushort)value;
					else
						adkcon &= (ushort)~value;
					break;
			}
		}

		private void StartDiskTransfer(uint insaddr)
		{
			//logger.LogTrace($"DSKLEN {dsklen:X4} @ {insaddr:X8}");

			if (dsklen == 0)
			{
				//interrupt.AssertInterrupt(Types.Interrupt.DSKBLK);
				//writing 0 to DSKLEN stops any in-progress DMA
				//and doesn't trigger an interrupt
				logger.LogTrace("START DMA dsklen==0");
				diskInterruptPending = -1;
				upcomingDiskDMA = -1;
				runningDMA = DiskTransferState.Idle;
				clearFifo();
				return;
			}


			//turn OFF disk DMA
			if (dsklen == 0x4000)
			{
				if (runningDMA != DiskTransferState.Idle && verbose)
					logger.LogTrace($"DMA CANCELLED 0x4000 {clock.Delta("DF")}");

				upcomingDiskDMA = -1;
				runningDMA = DiskTransferState.Idle;
				return;
			}

			if (runningDMA != DiskTransferState.Idle)
				logger.LogTrace($"DMA BAD STATE {runningDMA} {dsklen:X4} {upcomingDiskDMA} {clock.Delta("DF")}");

			//haven't started setting up disk DMA
			if (upcomingDiskDMA == 0)
			{
				return;
			}

			//first DMA enabled write
			if (upcomingDiskDMA == -1)
			{
				upcomingDiskDMA = (int)dsklen;
				return;
			}

			//second DMA enabled write == first DMA enabled write
			if (upcomingDiskDMA != dsklen)
			{
				upcomingDiskDMA = -1;
				return;
			}

			if (!dma.IsDMAEnabled(DMA.DSKEN))
				logger.LogTrace("Disk DMA is OFF in DMACON");

			if ((dsklen & (1<<15))==0)
				logger.LogTrace("DSKLEN Secondary DMAEN not set");

			if ((dsklen & (1<<14))!=0)
			{ 
				logger.LogTrace("Disk Write Not Supported");
				interrupt.AssertInterrupt(Types.Interrupt.DSKBLK);
				return;
			}

			int df = SelectedDrive();
			if (df == -1 || drive[df].disk == null || !drive[df].attached)
			{
				if (df != -1)
					logger.LogTrace($"Drive DF{df} Out of range! {(drive[df].disk == null?"no disk":"")} {(drive[df].attached?"":"not attached")}");
				interrupt.AssertInterrupt(Types.Interrupt.DSKBLK);
				return;
			}

			logger.LogTrace($"Reading DF{df} T:{drive[df].track} S:{drive[df].side} to {dskpt:X6} @{insaddr:X8} L:{dsklen&0x3fff:X4} ({dsklen & 0x3fff}) L/11:{(dsklen&0x3fff)/11} S:{((adkcon & (1u << 10)) != 0?"T":"F")}={dsksync:X4} {clock.Delta("DF")}");

			if (drive[df].track > 161)
			{
				logger.LogTrace($"Track {drive[df].track} {drive[df].track / 2}:{drive[df].track & 1} Out of range!");
				interrupt.AssertInterrupt(Types.Interrupt.DSKBLK);
				return;
			}

			dsklen &= 0x3fff;

			synced = (adkcon & (1u << 10)) == 0;

			clearFifo();

			//no sync required
			if (synced)
				runningFifo = true;

			//in cycle-accurate mode, turning the motor on is what primes the track cache
			if (settings.FloppySpeed == FloppySpeed.Immediate)
				trackCache[df].PrimeTrackData(true);

			//Not starting at the start of the track, we are starting where the current revolution is
			//that's in drive[i].IndexCounter which is counting down from INDEX_INTERRUPT_RATE

			//long startInTrack = INDEX_INTERRUPT_RATE - drive[df].indexCounter;//a number between 0 and INDEX_INTERRUPT_RATE

			//startInTrack -= 59000;
			//if (startInTrack < 0) startInTrack += INDEX_INTERRUPT_RATE;

			//long trackLen = drive[df].disk.GetTrack(drive[df].track, drive[df].side).Length;//should be 12688 bytes/6344 words for DOS tracks
			//trackLen /= 2;//trackLen in WORDS
			//uint trackPos = (uint)((startInTrack * trackLen) / INDEX_INTERRUPT_RATE);
			//if (verbose)
			//{
			//	logger.LogTrace($"SKIPPING S{(synced?1:0)} {dsksync:X4} {trackPos} [{trackLen} {startInTrack} {INDEX_INTERRUPT_RATE} , {startInTrack / (float)INDEX_INTERRUPT_RATE:F2}] @ {clock} T:{clock.Tick} {clock.Tick-lastTick} {clock.Tick - trackStart}");
			//	lastTick = clock.Tick;
			//}
			dmaReqStart = clock.Tick;
			//trackCache[df].ConsumeTrackData(trackPos);

			runningDMA = DiskTransferState.Reading;

			//data transfer will start at the next disk DMA slot, slots 7,9,11
		}

		private void DoImmediately()
		{
			uint totalconsumed = 0;

			dmalog.Clear();

			while (dsklen != 0)
			{
				uint dskconsumed = 0;

				foreach (ushort w in trackCache[SelectedDrive()].GetBuffer())
				{
					dskconsumed++;

					if (!synced)
					{
						if (w != dsksync) continue;
						interrupt.AssertInterrupt(Types.Interrupt.DSKSYNC);
						synced = true;
						continue;//don't copy the first DSKSYNC to the output
					}

					dmalog.Add(new Tuple<ushort, uint>(w, dskpt));

					chipRAM.ImmediateWrite(0, dskpt, w, Size.Word); dskpt += 2; dsklen--;
					if (dsklen == 0) break;
				}

				trackCache[SelectedDrive()].ConsumeTrackData(dskconsumed);
				totalconsumed += dskconsumed;
			}

			if (dmalog.Count() >= 5 && verbose)
			{ 
				var bytes = MFM.DecodeMfmOddEven(dmalog.Skip(1).Take(4).Select(x=>x.Item1).ToArray(), 2);
				logger.LogTrace($"First 4 words: {string.Join(" ", bytes.Select(b => $"{b:X2}"))} {clock.Tick}");
				//if (dmalog.Count() >= 29)
				//{ 
				//	var b2 = MFM.DecodeMfmOddEven(dmalog.Skip(1+28).Select(x => x.Item1).ToArray(), (dmalog.Count()-1-28)/2);
				//	logger.LogTrace($"{(string.Join("", b2.Select(x=>(x<32||x>127)?".":$"{(char)x}")))})");
				//}
			}

			//runningDMA = DiskTransferState.Reading;

			//now need to trigger DSKBLK interrupt to say we're all done

			//wait for a couple of scanlines, then trigger the DSKBLK interrupt
			//diskInterruptPending = 227 * 2;

			//wait until what would have been about the right amount of time, based on ~2 words per scanline
			diskInterruptPending = (227 * (int)totalconsumed) / 2;
			
			//wait until the next CCK
			//diskInterruptPending = 0;

			//do it now
			//interrupt.AssertInterrupt(Types.Interrupt.DSKBLK);
			return;
		}

		//called from Agnus for each disk DMA slot
		public void DoDMA()
		{
			//this means the last dma transfer has now occurred
			if (diskInterruptPending == -2)
			{
				if (verbose)
					logger.LogTrace($"DSKBLK -2 {dsklen:X4}");
				DoDSKBLK();
				return;
			}

			//there's no transfer in progress
			if (runningDMA == DiskTransferState.Idle)
				return;

			//there are no more words to transfer
			if (dsklen == 0)
				return;

			//DMA is turned off
			if (!dma.IsDMAEnabled(DMA.DSKEN))
				return;

			//it's unknown which drive to read from/write to
			if (SelectedDrive() == -1)
			{
				logger.LogTrace("DSKSEL = -1 during DMA");
				return;
			}

			//transfer all the disk data in one go
			if (settings.FloppySpeed == FloppySpeed.Immediate)
			{ 
				DoImmediately();
				return;
			}

			DoAsyncDMA();
		}

		private void DoAsyncDMA()
		{
			//are there any valid bits in the fifo
			if (dmaFifoValid == 0)
				return;

			//pull the first valid word in the fifo
			ushort word = 0;
			if      ((dmaFifoValid & 4) != 0) { word = (ushort)(dmaFifo >> 32); dmaFifoValid &= ~4; }
			else if ((dmaFifoValid & 2) != 0) { word = (ushort)(dmaFifo >> 16); dmaFifoValid &= ~2; }
			else if ((dmaFifoValid & 1) != 0) { word = (ushort)dmaFifo;         dmaFifoValid &= ~1; }

			dskdat = word;

			dmalog.Add(new Tuple<ushort,uint>(word,dskpt));

			if (dmalog.Count() == 5 && verbose)
			{
				var bytes = MFM.DecodeMfmOddEven(dmalog.Skip(1).Take(4).Select(x => x.Item1).ToArray(), 2);
				logger.LogTrace($"First 4 words: {string.Join(" ", bytes.Select(b => $"{b:X2}"))} {clock.Tick}");
				//if (dmalog.Count() >= 29)
				//{ 
				//	var b2 = MFM.DecodeMfmOddEven(dmalog.Skip(1+28).Select(x => x.Item1).ToArray(), (dmalog.Count()-1-28)/2);
				//	logger.LogTrace($"{(string.Join("", b2.Select(x=>(x<32||x>127)?".":$"{(char)x}")))})");
				//}
			}

			dma.WriteChip(DMASource.Agnus, dskpt, DMA.DSKEN, word, Size.Word);
			dskpt += 2; dsklen--;

			if (dsklen == 0)
			{
				if (verbose)
					logger.LogTrace($"Logged {dmalog.Count()} words");

				clearFifo();
				diskInterruptPending = -2;//227+50;//need to wait for the DMA to happen! (one scanline + a little bit for luck)
			}
		}

		private PRA pra;
		private PRB prb;

		private int SelectedDrive()
		{
			if ((prb & PRB.DSKSEL0) == 0) return 0;
			if ((prb & PRB.DSKSEL1) == 0) return 1;
			if ((prb & PRB.DSKSEL2) == 0) return 2;
			if ((prb & PRB.DSKSEL3) == 0) return 3;
			return -1;
		}
		
		public void WritePRA(uint insaddr, byte value)
		{
			if (verboseRegs)
			{
				logger.LogTrace("W PRA --R0PC--");
				logger.LogTrace($"      {((byte)(pra & PRA.MASK)).ToBin()}");
			}
			pra = ((PRA)value)&PRA.MASK;
		}

		public void WritePRB(uint insaddr, byte value)
		{
			PRB oldvalue = prb;
			prb = (PRB)value;

			if (verboseRegs)
			{
				logger.LogTrace("W PRB M3210SDS");
				logger.LogTrace($"      {((byte)prb).ToBin()}");
			}

			//which bits changed?
			PRB changes = prb ^ oldvalue;

			for (int i = 0; i < drive.Length; i++)
			{
				if (!drive[i].attached)
				{
					//needed for drive check in disk.resource
					if ((prb & drive[i].DSKSEL) == 0)
						pra |= PRA.DSKRDY;
					continue;
				}

				if ((prb & drive[i].DSKSEL) == 0)
				{
					//needed for drive check in disk.resource
					//disk is ready
					pra &= ~PRA.DSKRDY;

					uint lastSide = drive[i].side;
					drive[i].side = ((prb & PRB.DSKSIDE) == 0) ? 1u : 0;
					if (drive[i].side != lastSide)
						trackCache[i].PrimeTrackData(true);

					//update the motor status
					bool oldMotor = drive[i].motor;
					drive[i].motor = (prb & PRB.DSKMOTOR) == 0;
					if (!oldMotor && drive[i].motor)
					{
						//turned the motor on, fill the track data cache
						trackCache[i].PrimeTrackData(true);

						if (verbose)
							logger.LogTrace($"Turn motor {(drive[i].motor ? "on" : "off")} DF{i}");
					}
					else if (oldMotor && !drive[i].motor)
					{
						//turned the motor off, clear the track data cache
						trackCache[i].Reset();

						if (verbose)
							logger.LogTrace($"Turn motor {(drive[i].motor ? "on" : "off")} DF{i}");
					}

					if (!drive[i].diskinserted)
					{
						pra &= ~PRA.DSKCHANGE;
						drive[i].ready = false;
						continue;
					}

					if (drive[i].track == 0)
						pra &= ~PRA.DSKTRACK0;
					else
						pra |= PRA.DSKTRACK0;
					if (drive[i].writeProtected)
						pra &= ~PRA.DSKPROT;
					if (drive[i].ready)
					{
						pra &= ~PRA.DSKRDY;
						pra |= PRA.DSKCHANGE;
					}

					//step changed, and it's set
					if ((changes & PRB.DSKSTEP) != 0 && ((prb & PRB.DSKSTEP) != 0)) //step bit changed (Lo->Hi == Step)
					{
						pra |= PRA.DSKCHANGE;
						drive[i].ready = true;

						//if (verbose)
						//	logger.LogTrace($"step DF{i} {drive[i].track} {(((prb & PRB.DSKDIREC) != 0)?"in":"out")}");

						if ((prb & PRB.DSKDIREC) != 0)
						{
							//step in
							if (drive[i].track == 0)
							{
								//drive[i].state = DriveState.Track0Reached; //hit track 0, signal DSKTRACK0
								pra &= ~PRA.DSKTRACK0;
								//if (verbose)
								//	logger.LogTrace($"step DF{i} in at track 0");
							}
							else
							{
								drive[i].track--;
								trackCache[i].PrimeTrackData(true);
								//drive[i].state = DriveState.Track0NotReached;
								pra |= PRA.DSKTRACK0;
							}
						}
						else
						{
							//step out
							drive[i].track++;
							trackCache[i].PrimeTrackData(true);
							//drive[i].state = DriveState.Track0NotReached;
							pra |= PRA.DSKTRACK0;
						}
					}
				}
			}

			driveLights.DiskLight = drive[0].motor | drive[1].motor | drive[2].motor | drive[3].motor;
		}

		//there is also bit 4, DSKINDEX in CIAB icr register BFDD00

		//The disk controller can issue three kinds of interrupts:
		//	o DSKSYNC(level 5, INTREQ bit 12)-input stream matches the DSKSYNC register.
		//	o DSKBLK (level 1, INTREQ bit 1)-disk DMA has completed.
		//	o INDEX (level 6, 8520 Flag pin)-index sensor triggered

		public byte ReadPRA(uint insaddr)
		{
			if (verboseRegs)
			{
				logger.LogTrace("R PRA --R0PC--");
				logger.LogTrace($"      {((byte)(pra & PRA.MASK)).ToBin()}");
			}
			return (byte)(pra & PRA.MASK);
		}

		public byte ReadPRB(uint insaddr)
		{
			if (verboseRegs)
			{
				logger.LogTrace("R PRB M3210SDS");
				logger.LogTrace($"      {((byte)prb).ToBin()}");
			}
			return (byte)prb;
		}

		public void ReadICR(uint insaddr, byte icr)
		{
			//FLAG SERIAL TODALARM TIMERB TIMERA
			if (verboseRegs)
			{
				logger.LogTrace("      ---FSRBA");
				logger.LogTrace($"R ICR {icr.ToBin()} @ {insaddr:X8}");
			}
		}

		//disk change - set DSKCHANGE high, then momentarily pulse DSKSTEP (high, momentarily low, high)
		public void InsertDisk(int df)
		{
			drive[df].diskinserted = true;
			drive[df].ready = false;
			drive[df].track = 0;
		}

		public void RemoveDisk(int df)
		{
			drive[df].diskinserted = false;
			drive[df].ready = false;
		}

		public void ChangeDisk(int df, string filename)
		{
			drive[df].disk = diskLoader.DiskRead(filename);
			drive[df].diskinserted = true;
			drive[df].ready = false;
			drive[df].track = 0;
		}

		public void ReadyDisk()
		{
			pra &= ~PRA.DSKRDY;
		}

		public void Save(JArray obj)
		{
			var jo = PersistenceManager.ToJObject(this, "disk");

			var drv = new JArray();
			drive[0].Save(drv, "df0");
			drive[1].Save(drv, "df1");
			drive[2].Save(drv, "df2");
			drive[3].Save(drv, "df3");
			jo.Add("drives", drv);

			var csh = new JArray();
			trackCache[0].Save(csh, "df0");
			trackCache[1].Save(csh, "df1");
			trackCache[2].Save(csh, "df2");
			trackCache[3].Save(csh, "df3");
			jo.Add("caches", csh);

			obj.Add(jo);
		}

		public void Load(JObject obj)
		{
			if (!PersistenceManager.Is(obj, "disk")) return;

			drive[0].Load((JObject)obj["drives"][0]);
			drive[1].Load((JObject)obj["drives"][1]);
			drive[2].Load((JObject)obj["drives"][2]);
			drive[3].Load((JObject)obj["drives"][3]);

			trackCache[0].Load((JObject)obj["caches"][0]);
			trackCache[1].Load((JObject)obj["caches"][1]);
			trackCache[2].Load((JObject)obj["caches"][2]);
			trackCache[3].Load((JObject)obj["caches"][3]);

			PersistenceManager.FromJObject(this, obj);
		}
	}
}
