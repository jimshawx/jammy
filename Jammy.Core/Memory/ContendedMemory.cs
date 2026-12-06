using Jammy.Core.Interface.Interfaces;
using Jammy.Core.Types.Types;
using Microsoft.Extensions.Logging;

/*
	Copyright 2020-2026 James Shaw. All Rights Reserved.
*/

namespace Jammy.Core.Memory
{
	public abstract class ContendedMemory : Memory, IMemoryMappedDevice
	{
		private readonly IDMA dma;
		private readonly ILogger logger;
		private ulong contendedReads = 0;
		private ulong contendedWrites = 0;

		protected abstract CPUTarget target { get; }

		public ContendedMemory(IDMA dma, ILogger logger)
		{
			this.dma = dma;
			this.logger = logger;
		}

		public uint ContendedRead(uint insaddr, uint address, Size size)
		{
			uint v = 0;
			
			if (size == Size.Long)
			{
				contendedReads++;
				dma.ReadCPU(insaddr, target, address, Size.Word);
				v = dma.ChipsetSync() << 16;
				size = Size.Word;
				address += 2;
			}

			contendedReads++;
			dma.ReadCPU(insaddr, target, address, size);
			v |= dma.ChipsetSync();

			return v;
		}

		public void ContendedWrite(uint insaddr, uint address, uint value, Size size)
		{
			if (size == Size.Long)
			{
				contendedWrites++;
				dma.WriteCPU(insaddr, target, address, (ushort)(value >> 16), Size.Word);
				dma.ChipsetSync();
				size = Size.Word;
				address += 2;
			}
			contendedWrites++;
			dma.WriteCPU(insaddr, target, address, (ushort)value, size);
			dma.ChipsetSync();
		}
	}

	public abstract class MemoryMappedDevice
	{
		public abstract uint Read(uint insaddr, uint address, Size size);
		public abstract void Write(uint insaddr, uint address, uint value, Size size);

		public uint ImmediateRead(uint insaddr, uint address, Size size)
		{
			return Read(insaddr, address, size);
		}

		public void ImmediateWrite(uint insaddr, uint address, uint value, Size size)
		{
			Write(insaddr, address, value, size);
		}
	}
}
