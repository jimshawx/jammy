using Jammy.Core.Interface.Interfaces;
using Jammy.Core.Memory;
using Jammy.Core.Persistence;
using Jammy.Core.Types;
using Jammy.Core.Types.Enums;
using Jammy.Core.Types.Types;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;

/*
	Copyright 2020-2021 James Shaw. All Rights Reserved.
*/

namespace Jammy.Core.Custom.CIA
{
	//https://www.amigacoding.com/index.php?title=CIA_Memory_Map
	//http://www.theflatnet.de/pub/cbm/amiga/AmigaDevDocs/hard_f.html#f-2-3


	public abstract class CIA : ICIA
	{
		protected ILogger logger;
		protected IChipsetClock clock;

		public const int PRA = 0;
		public const int PRB = 1;
		public const int DDRA = 2;
		public const int DDRB = 3;
		public const int TALO = 4;
		public const int TAHI = 5;
		public const int TBLO = 6;
		public const int TBHI = 7;
		public const int TODLO = 8;
		public const int TODMID = 9;
		public const int TODHI = 10;
		public const int NA = 11;
		public const int SDR = 12;
		public const int ICR = 13;
		public const int CRA = 14;
		public const int CRB = 15;

		[Persist]
		protected readonly uint[] regs = new uint[16];

		protected abstract uint interruptLevel { get; }
		protected abstract char cia { get; }

		[Persist]
		protected byte icrr;
		//writing to regs[ICR] sets icr which controls which interrupts TO trigger.
		//icrr has the equivalent bits set for which interrupt WAS triggered. reset to 0 after read.

		[Persist]
		protected ushort timerA;
		[Persist]
		protected ushort timerB;

		[Persist]
		protected ushort timerAreset;
		[Persist]
		protected ushort timerBreset;

		protected IInterrupt interrupt;

		[Persist]
		protected uint todAlarm;
		[Persist]
		protected uint todLatch;

		[Persist]
		protected uint todTimer;

		[Persist]
		protected bool todStopped;
		[Persist]
		protected bool todLatched;

		[Persist]
		protected int outputShift;

		/* debugging */
		private uint timerAstart;
		private ushort timerAlen;
		private uint timerBstart;
		private ushort timerBlen;
		/* debugging */

		public virtual void Emulate()
		{
			//timer A running
			if ((regs[CIA.CRA] & (uint)CR.START) != 0)
			{
				//timer A
				timerA--;

				if (timerA == 0xffff)
				{
					AssertICR(ICRB.TIMERA);

					//SPMODE == 1, when Timer A underflows, the shift register is clocked out 1 bit
					if (outputShift > 0 && (regs[CIA.CRA] & (uint)CR.CRA_SPMODE) != 0)
					{
						regs[CIA.SDR] <<= 1;
						outputShift--;
						if (outputShift == 0)
							AssertICR(ICRB.SERIAL);
					}

					//logger.LogTrace($"STOP  CIA{cia} TIMER A {clock} {((clock.Tick - timerAstart) * 2) / 10} {timerAlen}");

					//one shot mode?
					if ((regs[CIA.CRA] & (uint)CR.RUNMODE) != 0)
						regs[CIA.CRA] &= ~(uint)CR.START;
					//else
					//	logger.LogTrace("RESTART");

					//reset the timer
					timerA = timerAreset;

					//INMODE == 2, Timer B ticks when Timer A underflows
					if (((regs[CIA.CRB] >> 5) & 3) == 2)
						RunTimerB();
				}
			}

			//INMODE == 0, Timer B ticks on the CIA clock
			if (((regs[CIA.CRB] >>5)&3) == 0)
				RunTimerB();
		}

		private void RunTimerB()
		{
			//timer B running
			if ((regs[CIA.CRB] & (uint)CR.START) != 0)
			{
				//timer B
				timerB--;

				if (timerB == 0xffff)
				{
					AssertICR(ICRB.TIMERB);

					//logger.LogTrace($"STOP  CIA{cia} TIMER B {clock} {((clock.Tick - timerBstart) * 2) / 10} {timerBlen}");

					//one shot mode?
					if ((regs[CIA.CRB] & (uint)CR.RUNMODE) != 0)
						regs[CIA.CRB] &= ~(uint)CR.START;
					//else
					//	logger.LogTrace("RESTART");

					//reset the timer
					timerB = timerBreset;
				}
			}
		}

		protected void IncrementTODTimer()
		{
			if (!todStopped)
			{
				todTimer++;
				todTimer &= 0xffffff;

				CheckTODAlarm();
			}
		}

		private void CheckTODAlarm()
		{
			if (todTimer == todAlarm && (regs[CIA.ICR] & (uint)ICRB.TODALARM) != 0)
			{
				//logger.LogTrace($"{cia}TOD ALARM {todTimer}");
				AssertICR(ICRB.TODALARM);
			}
		}

		private void AssertICR(ICRB icrb)
		{
			icrr |= (byte)(ICRB.IR | icrb);
			AssertInterrupt();
		}

		private void AssertInterrupt()
		{
			//if there are any unmasked bits in ICRR then the Paula INTREQ will be set
			if ((icrr & regs[CIA.ICR] & 0x7f) != 0)
				interrupt.AssertInterrupt(interruptLevel);
		}

		public virtual void Reset()
		{
			for (int i = 0; i < 16; i++)
				regs[i] = 0;
			
			//regs[CIA.PRA] = 0xff;
			
			timerA = 0xffff;
			timerB = 0xffff;
			timerAreset = timerA;
			timerBreset = timerB;

			todStopped = false;
			todLatched = false;
			todTimer = 0;
			todAlarm = 0;

			icrr = 0;
		}

		protected byte GetReg(uint address, Size size)
		{
			if (size != Size.Byte)
				throw new UnknownInstructionSizeException(address, 0);

			return (byte)((address >> 8) & 0xf);
		}

		public byte Read(uint insaddr, uint address)
		{
			return (byte)ReadByte(insaddr, address);
		}

		public abstract uint ReadByte(uint insaddr, uint address);

		protected uint Read(byte reg)
		{
			switch (reg)
			{
				case CIA.ICR:
					byte p = icrr;
					icrr = 0; 
					AssertInterrupt();
					return p;
				case CIA.TAHI: return (uint)(timerA >> 8);
				case CIA.TALO: return timerA;
				case CIA.TBHI: return (uint)(timerB >> 8);
				case CIA.TBLO: return timerB;
				case CIA.TODLO:
					//LogTODTimer('R');
					uint rv;
					if (todLatched) rv = todLatch & 0xff;
					else rv = todTimer & 0xff;
					todLatched = false;
					return rv;
				case CIA.TODMID:
					//LogTODTimer('R');
					if (todLatched) return (todLatch >> 8) & 0xff;
					else return (todTimer >> 8) & 0xff;
				case CIA.TODHI://reading TODHI latches the values read from TOD until TODLO is read.  HRM p344.
					//LogTODTimer('R');
					todLatch = todTimer;
					todLatched = true;
					return todLatch >> 16;
				default: return (uint)regs[reg];
			}
		}

		public void Write(uint insaddr, uint address, byte value)
		{
			WriteByte(insaddr, address, value);
		}

		public abstract void WriteByte(uint insaddr, uint address, uint value);

		protected void Write(uint insaddr, byte reg, uint value)
		{
			switch (reg)
			{
				case CIA.ICR:
					if ((value & 0x80) != 0)
						regs[CIA.ICR] |= (byte)value;
					else
						regs[CIA.ICR] &= (byte)~value;
					AssertInterrupt();
					break;

				case CIA.TAHI:
					timerAreset = (ushort)((timerAreset & 0x00ffu) | (value << 8));
					if (((regs[CIA.CRA] & (uint)CR.START) == 0) || ((regs[CIA.CRA] & (uint)CR.RUNMODE) != 0))
					{
						timerA = timerAreset;
						if ((regs[CIA.CRA] & (uint)CR.RUNMODE) != 0)
						{ 
							regs[CIA.CRA] |= (uint)CR.START; //start the timer
							//logger.LogTrace($"START CIA{cia} TIMER A {timerA} {clock}");
						}
						timerAlen = timerA;
						timerAstart = clock.Tick;
					}
					break;
				case CIA.TALO:
					timerAreset = (ushort)((timerAreset & 0xff00u) | value);
					break;

				case CIA.TBHI:
					timerBreset = (ushort)((timerBreset & 0x00ffu) | (value << 8));
					if (((regs[CIA.CRB] & (uint)CR.START) == 0) || ((regs[CIA.CRB] & (uint)CR.RUNMODE) != 0))
					{
						timerB = timerBreset;
						if ((regs[CIA.CRB] & (uint)CR.RUNMODE) != 0)
						{ 
							regs[CIA.CRB] |= (uint)CR.START;//start the timer
							//logger.LogTrace($"START CIA{cia} TIMER B {timerA} {clock}");
						}
						timerBlen = timerB;
						timerBstart = clock.Tick;
					}
					break;
				case CIA.TBLO:
					timerBreset = (ushort)((timerBreset & 0xff00u) | value);
					break;

				case CIA.CRA:
					if ((value & (uint)CR.LOAD) != 0)
						timerA = timerAreset;
					value &= ~(uint)CR.LOAD;

					if (((value >> 5) & 1) != 0)
					{ 
						logger.LogTrace($"A inmode: {(value >> 5) & 1} unsupported, stopping Timer A");
						value &= ~(uint)CR.START;
					}

					regs[CIA.CRA] = (byte)value;
					break;

				case CIA.CRB:
					if ((value & (uint)CR.LOAD) != 0)
						timerB = timerBreset;
					value &= ~(uint)CR.LOAD;

					if (((value >> 5) & 3) != 0 && ((value >> 5) & 3) != 2)
					{ 
						logger.LogTrace($"B inmode: {(value >> 5) & 3} unsupported, stopping Timer B");
						value &= ~(uint)CR.START;
					}

					regs[CIA.CRB] = (byte)value;
					break;

				case CIA.TODLO:
					if ((regs[CIA.CRB] & (uint)CR.CRB_ALARM) != 0)
					{
						todAlarm = (todAlarm & 0xffff00) | (value & 0xff);
						//LogTODAlarm('W');
					}
					else
					{
						todTimer = (todTimer & 0xffff00) | (value & 0xff);
						todStopped = false;
						//LogTODTimer('W');
					}
					//CheckTODAlarm();
					//todStopped = false;
					break;

				case CIA.TODMID:
					if ((regs[CIA.CRB] & (uint)CR.CRB_ALARM) != 0)
					{
						todAlarm = (todAlarm & 0xff00ff) | ((value & 0xff) << 8);
						//LogTODAlarm('W');
					}
					else
					{
						todTimer = (todTimer & 0xff00ff) | ((value & 0xff) << 8);
						todStopped = true;
						//LogTODTimer('W');
					}
					//CheckTODAlarm();
					//todStopped = true;
					break;

				case CIA.TODHI:
					if ((regs[CIA.CRB] & (uint)CR.CRB_ALARM) != 0)
					{
						todAlarm = (todAlarm & 0x00ffff) | ((value & 0xff) << 16);
						//LogTODAlarm('W');
					}
					else
					{
						todTimer = (todTimer & 0x00ffff) | ((value & 0xff) << 16);
						todStopped = true;//writing TODHI/TODMID stops the TOD timer until TODLO is written. HRM p344.
						//LogTODTimer('W');
					}
					//CheckTODAlarm();
					//todStopped = true;//todo: is the TOD stopped when writing the alarm?
					break;

				case CIA.SDR:
					regs[reg] = (byte)value;
					outputShift = 8;
					break;

				default:
					regs[reg] = (byte)value;
					break;
			}
		}

		private void LogTODAlarm(char rw)
		{
			//logger.LogTrace($"{rw} {cia}TODA {todAlarm:X6}");
		}
		private void LogTODTimer(char rw)
		{
			//logger.LogTrace($"{rw} {cia}TOD  {todTimer:X6} {(todStopped?"stopped":"running")}");
		}

		//only used from the Debugger
		public void DebugSetICR(ICRB i)
		{
			//enable the interrupt mask
			regs[ICR] |= (byte)i;
			//flag the interrupt
			AssertICR(i);
		}

		//snoop ICR read, because reading it via the usual interface will clear it
		public byte SnoopICRR()
		{
			return icrr;
		}

		public void SerialInterrupt()
		{
			AssertICR(ICRB.SERIAL);
		}

		public void FlagInterrupt()
		{
			AssertICR(ICRB.FLAG);
		}

		public void Save(JArray obj)
		{
			var jo = PersistenceManager.ToJObject(this, ("cia" + cia).ToLower());
			obj.Add(jo);
		}

		public virtual void Load(JObject obj)
		{
			PersistenceManager.FromJObject(this, obj);
		}
	}

	public class CIAMemory : MemoryMappedDevice, ICIAMemory
	{
		protected readonly ICIAAOdd ciaa;
		protected readonly ICIABEven ciab;

		public CIAMemory(ICIAAOdd ciaa, ICIABEven ciab)
		{
			this.ciaa = ciaa;
			this.ciab = ciab;
		}

		public bool IsMapped(uint address)
		{
			return (address & 0xe00000) == 0xa00000;
		}

		readonly MemoryRange memoryRange = new MemoryRange(0xa00000, 0x200000);
		public List<MemoryRange> MappedRange()
		{
			return new List<MemoryRange> {memoryRange};
		}

		public override uint Read(uint insaddr, uint address, Size size)
		{
			if (size == Size.Word) return (Read(insaddr, address, Size.Byte) << 8) | Read(insaddr, address + 1, Size.Byte);
			else if (size == Size.Long) return (Read(insaddr, address, Size.Byte) << 24) |
												(Read(insaddr, address + 1, Size.Byte) << 16) |
												(Read(insaddr, address + 2, Size.Byte) << 8) |
												Read(insaddr, address + 3, Size.Byte);

			if ((address & 0x1001) == 1)
				return ciaa.Read(insaddr, address);
			else if ((address & 0x2001) == 0)
				return ciab.Read(insaddr, address);

			return 0;
		}

		public override void Write(uint insaddr, uint address, uint value, Size size)
		{
			if (size == Size.Word) { Write(insaddr, address, value >> 8, Size.Byte); Write(insaddr, address + 1, value, Size.Byte); return; }
			else if (size == Size.Long) { 
									Write(insaddr, address, value >> 24, Size.Byte);
									Write(insaddr, address + 1, value >> 16, Size.Byte);
									Write(insaddr, address + 2, value >> 8, Size.Byte);
									Write(insaddr, address + 3, value, Size.Byte);
									return;
									}

			if ((address & 0x1001) == 1)
				ciaa.Write(insaddr, address, (byte)value);
			else if ((address & 0x2001) == 0)
				ciab.Write(insaddr, address, (byte)value);
		}

		public virtual bool IsPending()
		{
			return false;
		}

		public virtual void ExecutePending()
		{
			throw new System.NotImplementedException();
		}
	}

	public class ContendedCIAMemory : CIAMemory, ICIAMemory
	{
		private enum CIAPending
		{
			None,
			Read,
			Write
		}

		private CIAPending pending;
		private uint pendingAddress;
		private uint pendingValue;
		private Size pendingSize;
		private uint pendingInsaddr;

		public ContendedCIAMemory(ICIAAOdd ciaa, ICIABEven ciab) : base(ciaa, ciab)
		{
		}

		public new uint Read(uint insaddr, uint address, Size size)
		{
			pendingAddress = address;
			pendingSize = size;
			pendingInsaddr = insaddr;
			pending = CIAPending.Read;

			return ImmediateRead(insaddr, address, size);
		}

		public new void Write(uint insaddr, uint address, uint value, Size size)
		{
			pendingAddress = address;
			pendingValue = value;
			pendingSize = size;
			pendingInsaddr = insaddr;
			pending = CIAPending.Write;
		}

		public override bool IsPending()
		{
			return pending != CIAPending.None;
		}

		public override void ExecutePending()
		{
			if (pending == CIAPending.Read)
			{
				//just here to eat the time slot
			}
			else if (pending == CIAPending.Write)
			{
				ImmediateWrite(pendingInsaddr, pendingAddress, pendingValue, pendingSize);
			}
			pending = CIAPending.None;
		}
	}
}
