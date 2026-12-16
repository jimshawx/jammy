using Jammy.Core.Types.Enums;
using Jammy.Core.Types.Types;
using System;
using System.IO;

/*
	Copyright 2020-2024 James Shaw. All Rights Reserved.
*/

namespace Jammy.Core.Interface.Interfaces
{
	public interface ICustomRead
	{
		ushort Read(uint insaddr, uint address);
	}
	public interface ICustomWrite
	{
		void Write(uint insaddr, uint address, ushort value);
	}

	public interface IReadWritePRA
	{
		void WritePRA(uint insaddr, byte value);
		byte ReadPRA(uint insaddr);
	}
	public interface IReadWritePRB
	{
		void WritePRB(uint insaddr, byte value);
		byte ReadPRB(uint insaddr);
	}

	public interface IReadICR
	{
		void ReadICR(uint insaddr, byte icr);
	}

	public interface ICustomReadWrite : ICustomRead, ICustomWrite { }

	public interface IAudio : IEmulate, ICustomReadWrite, IDebugChipsetRead, IStatePersister
	{
		void WriteDMACON(ushort v);
		void WriteINTREQ(ushort v);
		void WriteINTENA(ushort v);
	}

	public interface IBattClock : IReset, IMemoryMappedDevice, IStatePersister { }

	public interface IMotherboard : IReset, IMemoryMappedDevice { }

	public interface IBlitter : IReset, ICustomReadWrite, IEmulate, IDebugChipsetRead, IStatePersister
	{
		void Logging(bool enabled);
		void Dumping(bool enabled);
		void BlitMode();
		void LineMode();
		bool IsIdle();
	}
	public interface ICIA : IEmulate, IStatePersister
	{
		byte SnoopICRR();
		void SerialInterrupt();
		void FlagInterrupt();
		void DebugSetICR(ICRB i);
		byte Read(uint insaddr, uint address);
		void Write(uint insaddr, uint address, byte value);
	}
	public interface ICIAAOdd : ICIA { }
	public interface ICIABEven : ICIA { }
	public interface ICIAMemory : IMemoryMappedDevice
	{
		bool IsPending();
		void ExecutePending();
	}

	public interface ICopper : IEmulate, ICustomReadWrite, IRequiresDMA, IDebugChipsetRead, IStatePersister
	{
		void Dumping(bool enabled);
		string GetDisassembly();
	}
	public interface IDiskDrives : IEmulate, ICustomReadWrite, IReadWritePRA, IReadWritePRB, IReadICR, IDebugChipsetRead, IStatePersister
	{
		void InsertDisk(int df);
		void RemoveDisk(int df);
		void ChangeDisk(int df, string fileName);
		void ReadyDisk();
		void Init(IDMA dma, ICIABEven ciab, IChipRAM memory);
		void DoDMA();
	}
	public interface IKeyboard : IEmulate
	{
		byte ReadKey();
		void SetCIA(ICIAAOdd ciaa);
		void WriteCRA(uint insaddr, byte value);
	}

	public interface IMouse : IEmulate, ICustomReadWrite, IReadWritePRA, IDebugChipsetRead { }

	public interface IInterrupt : IEmulate
	{
		void AssertInterrupt(uint intreq, bool asserted = true);
		void SetPaulaInterruptLevel(uint intreq, uint intena);
		void Init(IChips custom, ICPU cpu);
		ushort GetInterruptLevel();
		void SetGayleInterruptLevel(uint level);
	}

	public interface ISerial : IEmulate, ICustomReadWrite, IDebugChipsetRead
	{
		void WriteINTREQ(ushort v);
	}

	public interface IDebugChipsetRead
	{
		uint DebugChipsetRead(uint address, Size size);
	}

	public interface IDebugRead
	{
		uint DebugRead(uint address, Size size);
	}

	public interface IDebugWrite
	{
		void DebugWrite(uint address, uint value, Size size);
	}

	public interface IDebuggableMemory : IDebugRead, IDebugWrite { }

	public interface IChips : IMemoryMappedDevice, IDebugChipsetRead, IStatePersister, IEmulate
	{
		void Init(IBlitter blitter, ICopper copper, IAudio audio, IAgnus agnus, IDenise denise, IDMA dma);
		void ImmediateWriteWide(uint address, ulong value);
	}

	public interface IMemoryInterceptor
	{
		void Write(uint insaddr, uint address, uint value, Size size);
		void Read(uint insaddr, uint address, uint value, Size size);
		void Fetch(uint insaddr, uint address, uint value, Size size);
	}

	public interface IMemoryMapper : IMemoryMappedDevice, IReset
	{
		void AddMemoryIntercept(IMemoryInterceptor interceptor);
		uint Fetch(uint insaddr, uint address, Size size);
	}

	public interface IAmiga
	{
		void Start(Action refreshCallback);
		void Reset();
	}

	public interface IEmulation
	{
		void Start(Action refreshCallback);
		void Reset();
	}

	public interface IMachineIdentifier
	{
		string Id { get; }
	}

	public interface IKickstartROM : IMemoryMappedDevice, IDebuggableMemory
	{
		void SetMirror(bool mirrored);
		bool IsPresent();
	}

	public interface IExtendedKickstartROM : IMemoryMappedDevice, IDebuggableMemory { }

	public interface IZorro
	{
		void AddConfiguration(ZorroConfiguration configuration, IExpansionROM expansion = null);
		void ConfigureAllDevices();
	}

	public interface IZorro2 : IMemoryMappedDevice, IReset { }
	public interface IZorro3 : IMemoryMappedDevice, IReset { }

	public interface IPersistableRAM { }

	public interface IChipRAM : IMemoryMappedDevice, IDebuggableMemory, IPersistableRAM
	{
		ulong Read64(uint address);
		MemoryStream ToBmp(int w);
		void FromBmp(Stream m);
	}

	public interface ITrapdoorRAM : IMemoryMappedDevice, IDebuggableMemory, IPersistableRAM { }
	public interface IUnmappedMemory : IMemoryMappedDevice, IDebuggableMemory { }
	public interface IZorroRAM : IMemoryMappedDevice, IDebuggableMemory, IPersistableRAM
	{
		void UpdateBaseAddress(uint baseAddress);
		void Reset();
		bool IsActive(out ulong length);
	}

	public interface IMotherboardRAM : IMemoryMappedDevice, IDebuggableMemory, IPersistableRAM { }
	public interface ICPUSlotRAM : IMemoryMappedDevice, IDebuggableMemory, IPersistableRAM { }

	public interface IIDEController : IReset
	{
		void DebugAck();
		public uint Read(uint insaddr, uint address, Size size);
		public void Write(uint insaddr, uint address, uint value, Size size);
	}

	public interface IHardDriveLoader
	{
		IHardDrive DiskRead(string diskFileName, int diskNo);
	}

	public interface IHardDrive
	{
		ushort[] GetDriveId();
		int Heads { get; }
		int Sectors { get; }
		int DiskNumber { get; }
		byte ConfiguredParamsSectorsPerTrack { get; set; }
		byte ConfiguredParamsHeads { get; set; }
		void SyncDisk();
		void BeginRead(ushort[] src);
		void BeginRead(uint address, byte sectorCount);
		void BeginWrite(uint address);
		ushort Read();
		void Write(ushort v);
		void Dispose();
	}

	public interface IDiskController : IMemoryMappedDevice, IReset { }
	public interface IA4000IDEController : IReset { }
	public interface IA1200IDEController : IDiskController { }
	public interface IA4000DiskController : IDiskController { }
	public interface IA3000DiskController : IDiskController { }

	public interface IA4000SCSIController : IReset
	{
		public uint Read(uint insaddr, uint address, Size size);
		public void Write(uint insaddr, uint address, uint value, Size size);
	}
	public interface IA3000SCSIController : IReset
	{
		public uint Read(uint insaddr, uint address, Size size);
		public void Write(uint insaddr, uint address, uint value, Size size);
	}
	public interface IAkiko : IMemoryMappedDevice, IEmulate
	{
		void Init(IMemoryMapper memory);
	}

	public interface IZorroConfigurator { }

	public interface IDenise : IEmulate, ICustomReadWrite, IDebugChipsetRead, IStatePersister
	{
		void WriteWide(uint address, ulong value); 
		uint[] DebugGetPalette();
		void Strobe();
	}

	public interface IBpldatPix : IStatePersister
	{
		void Clear();
		void NextPixel();
		void SetPixelBitMask(uint pixelBits);
		void WriteBitplanes(ref ulong[] bpldat, int oddeven);
		uint GetPixel(int planes);
	}

	public interface IRequiresDMA
	{
		void Init(IDMA dma);
	}

	public interface IAgnus : IEmulate, ICustomReadWrite, IDebugChipsetRead, IBulkMemoryRead, IStatePersister, IPersistableRAM { }

	public interface IChipsetClock : IEmulate, IStatePersister
	{
		uint DisplayScanlines { get; }
		uint DisplayHorizontal { get; }

		uint HorizontalPos { get; }
		uint CopperHorizontalPos { get; }
		uint VerticalPos { get; }
		uint Tick { get; }
		ChipsetClockState ClockState { get; }

		void UpdateClock();
		uint LongFrame();
		uint LongLine();

		string TimeStamp();
		void SetClock(uint v, uint h);
		bool IsAgnusSlot();
		bool IsCopperSlot();
		bool IsCopperWaitMatchBlocked();
	}

	public interface IPSUClock : IEmulate
	{
		ulong CurrentTick { get; }
	}

	public interface ICPUClock : IEmulate
	{
		void WaitForTick();
	}
}
