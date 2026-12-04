using Jammy.Core.Interface.Interfaces;
using Jammy.Core.Types;
using Jammy.Core.Types.Types;
using Microsoft.Extensions.Logging;
using System.Collections.Generic;
using System.Numerics;

/*
	Copyright 2020-2021 James Shaw. All Rights Reserved.
*/

namespace Jammy.Core
{
	public sealed class Interrupt : IInterrupt
	{
		private IChips custom;
		private ICPU cpu;

		public static readonly uint[] priority = [1, 1, 1, 2, 3, 3, 3, 4, 4, 4, 4, 5, 5, 6, 6, 7];
		private readonly Queue<uint> interruptLevelQueue;
		private readonly ILogger logger;

		public Interrupt(ILogger<Interrupt> logger)
		{
			this.logger = logger;
			logger.LogTrace("Interrupt Construction");
			interruptLevelQueue = new Queue<uint>();
		}

		public static uint CPUPriority(uint interrupt)
		{
			return priority[interrupt];
		}

		public void Init(IChips custom, ICPU cpu)
		{
			this.custom = custom;
			this.cpu = cpu;
		}

		public void Reset()
		{
			paulaInterruptLevel = 0;
		}

		//todo:
		//delay interrupt by N cpu instructions (Blitter Miracle wants this > 1)
		//it's certainly true that raising an interrupt can be slow, but clearing the interrupt
		//can't be delayed because it could then still be raised when the ensuing rte is executed and the 
		//ISR would be retriggered
		private const int PAULA_INTERRUPT_LATENCY = 0;

		public void Emulate()
		{
		}

		private uint paulaInterruptLevel;

		//This is called once per instruction
		public ushort GetInterruptLevel()
		{
			//interruptLevelQueue.Enqueue(paulaInterruptLevel);
			//if (interruptLevelQueue.Count <= PAULA_INTERRUPT_LATENCY)
			//	return 0;
			//interruptLevelQueue.TryDequeue(out uint i);
			//return (ushort)(uint)i;
			//return (ushort)(uint)interruptLevelQueue.Dequeue();
			return (ushort)paulaInterruptLevel;
		}

		public void AssertInterrupt(uint intreq, bool asserted = true)
		{
			uint mask = (1u << (int)intreq);
			if (asserted) mask |= 0x8000;
			custom.ImmediateWrite(0, ChipRegs.INTREQ, mask, Size.Word);
		}

		public void SetPaulaInterruptLevel(uint intreq, uint intena)
		{
			paulaInterruptLevel = 0;

			//all interrupts disabled
			if ((intena & (1 << (int)Types.Interrupt.INTEN)) == 0) return;

			intreq &= intena;
			if (intreq == 0) return;

			//for (int i = (int)Types.Interrupt.EXTER; i >= 0; i--)
			//{
			//	if ((intreq & (1u << i)) != 0)
			//	{
			//		paulaInterruptLevel = CPUPriority((uint)i);
			//		break;
			//	}
			//}
			//same result but faster
			paulaInterruptLevel = CPUPriority((uint)BitOperations.Log2(intreq));

			//if (cpu is IMoiraCPU)
			//{
			//	((IMoiraCPU)cpu).CheckInterrupt();
			//}
		}

		public void SetGayleInterruptLevel(uint level)
		{
			//set CPU level using Paula INTREQ
			if ((level & (1 << 2)) != 0) AssertInterrupt(Types.Interrupt.PORTS);
			if ((level & (1 << 3)) != 0) AssertInterrupt(Types.Interrupt.COPPER);
			if ((level & (1 << 6)) != 0) AssertInterrupt(Types.Interrupt.EXTER);
		}
	}
}
