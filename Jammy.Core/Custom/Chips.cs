using Jammy.Core.Interface.Interfaces;
using Jammy.Core.Memory;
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
	Copyright 2020-2021 James Shaw. All Rights Reserved.
*/

namespace Jammy.Core.Custom
{
	public class Chips : IMemoryMappedDevice, IChips, IDebugKeys
	{
		private readonly IInterrupt interrupt;
		private readonly IDiskDrives diskDrives;

		private ICopper copper;
		private IBlitter blitter;
		private IAgnus agnus;
		private IDenise denise;
		private readonly IMouse mouse;
		private readonly ISerial serial;
		private IPipelineDelay agnus3CycleDelay;
		protected IDMA dma;
		private readonly EmulationSettings settings;
		private readonly ILogger logger;
		private IAudio audio;

		public Chips(IInterrupt interrupt, IDiskDrives diskDrives, IMouse mouse, ISerial serial,
			IOptions<EmulationSettings> settings, ILogger<Chips> logger)
		{
			this.interrupt = interrupt;
			this.diskDrives = diskDrives;
			this.mouse = mouse;
			this.serial = serial;
			this.settings = settings.Value;
			this.logger = logger;
		}

		//private bool blitterDebugging = false;
		//private bool blitterDumping = false;
		public void DebugKeyDown(int obj)
		{
			//if (obj == (int)VK.VK_F2)
			//{
			//	blitterDebugging ^= true;
			//	logger.LogTrace($"Blitter Debugging {(blitterDebugging?"enabled":"disabled")}");
			//	blitter.Logging(blitterDebugging);
			//	copper.Dumping(blitterDebugging);
			//}

			//if (obj == (int)VK.VK_F4)
			//{
			//	blitterDumping ^= true;
			//	blitter.Dumping(blitterDumping);
			//}
			if (obj == (int)VK.VK_F4) blitter.BlitMode();
			if (obj == (int)VK.VK_F2) blitter.LineMode();
		}

		public void DebugKeyUp(int obj){}

		public void Init(IBlitter blitter, ICopper copper, IAudio audio, IAgnus agnus, IDenise denise, IDMA dma)
		{
			this.blitter = blitter;
			this.copper = copper;
			this.audio = audio;
			this.agnus = agnus;
			this.agnus3CycleDelay = new PipelineDelay(3, agnus);
			this.denise = denise;
			this.dma = dma;
		}

		private uint lisaid;
		private ushort intena;
		private ushort intreq;

		public void Emulate()
		{
			agnus3CycleDelay.Emulate();
		}

		public void Reset()
		{
			//http://eab.abime.net/showthread.php?t=72300
			switch (settings.ChipSet)
			{
				case ChipSet.OCS:
					//OCS, setting this means KS3.1 sees OCS and gets copper list right for this
					//LISAID doesn't exist on OCS (OCS Denise 8362 just returns last value on bus).
					lisaid = 0xffff;
					break;
				case ChipSet.ECS:
					lisaid = 0x00fc;//LISA (0x00fc ECS Denise 8373) 
					break;
				case ChipSet.AGA:
					lisaid = 0x00f8;//Lisa returns 0xF8, upper byte is 0 for A1200, non-zero for A4000
					break;
			}
			intena = 0;
			intreq = 0;
		}

		private readonly MemoryRange memoryRange = new MemoryRange(0xc00000, 0x200000);

		public bool IsMapped(uint address)
		{
			return (address >> 21) == 6;
		}

		public List<MemoryRange> MappedRange()
		{
			return new List<MemoryRange> {memoryRange};
		}

		private int REG(uint address)
		{
			return (int)(address & 0x00000ffe) >> 1;
		}

		private HashSet<uint> unmappedReads = new HashSet<uint>();

		public uint Read(uint insaddr, uint address, Size size)
		{
			uint originalAddress = address;
			address |= 0xdf0000;
			address &= 0xdffffe;

			if (size == Size.Byte)
			{
				uint r0 = Read(insaddr, address, Size.Word);
				byte r = (byte)(((originalAddress & 1) != 0) ? r0 : (r0 >> 8));
				//if ((originalAddress & 1) != 0) logger.LogTrace($"Read from odd address {originalAddress:X8} {r0:X4} {r:X2} {ChipRegs.Name(address)}");
				return r;
			}

			if (size == Size.Long)
			{
				uint r0 = Read(insaddr, address, Size.Word);
				uint r1 = Read(insaddr, address + 2, Size.Word);
				return (r0 << 16) | r1;
			}

			/*
			 these are the only chip registers that can be read from outside
			BLTDDAT->Blitter
			DMACONR->Chips
			VPOSR->Agnus
			VHPOSR->Agnus
			DSKDATR->disk drives
			JOY0DAT->mouse
			JOY1DAT->mouse
			CLXDAT->Denise
			ADKCONR->Audio,disk drives
			POT0DAT->mouse
			POT1DAT->mouse
			POTINP/POTGOR->mouse
			SERDATR->serial
			DSKBYTR->disk drives
			INTENAR->Chips
			INTREQR->Chips
			DENISEID/LISAID->Chips		
			 */

			int reg = REG(address);

			switch (address)
			{
				case ChipRegs.VPOSR:
				case ChipRegs.VHPOSR:
				case ChipRegs.HHPOSR:
					return agnus.Read(insaddr, address);
				case ChipRegs.CLXDAT:
				case ChipRegs.STREQU:
				case ChipRegs.STRHOR:
				case ChipRegs.STRLONG:
				case ChipRegs.STRVBL:
					return denise.Read(insaddr, address);
				case ChipRegs.BLTDDAT:
					return blitter.Read(insaddr, address);
				case ChipRegs.COPJMP1:
				case ChipRegs.COPJMP2:
					return copper.Read(insaddr, address);
				case ChipRegs.DSKDATR:
				case ChipRegs.DSKBYTR:
					return diskDrives.Read(insaddr, address);
				case ChipRegs.JOY0DAT:
				case ChipRegs.JOY1DAT:
				case ChipRegs.POTGOR:
				case ChipRegs.POT0DAT:
				case ChipRegs.POT1DAT:
					return mouse.Read(insaddr, address);
				case ChipRegs.ADKCONR:
					return (ushort)(audio.Read(insaddr, address) | diskDrives.Read(insaddr, address));
				case ChipRegs.DMACONR:
					return dma.Read(insaddr, address);
				case ChipRegs.INTENAR:
					return (uint)(intena & 0x7fff);
				case ChipRegs.INTREQR:
					return (uint)(intreq & 0x7fff);
				case ChipRegs.LISAID:
					logger.LogTrace($"LISAID Check @{insaddr:X8}");
					return lisaid;
				case ChipRegs.SERDATR:
					return serial.Read(insaddr, address);
			}

			if ((originalAddress >> 12) == 0xdff)
			{
				if (unmappedReads.Add(insaddr))
					logger.LogTrace($"R UNMAPPED {ChipRegs.Name(address)} {originalAddress:X8} @{insaddr:X8}");
			}
			//almost certainly, this is code using clr.x on a chip register.  you were TOLD not to do that!
			return 0;
		}

		public void Write(uint insaddr, uint address, uint value, Size size)
		{
			uint originalAddress = address;
			address |= 0xdf0000;
			address &= 0xdffffe;

			if (size == Size.Byte)
			{
				//if ((originalAddress & 1) != 0) logger.LogTrace($"Write to odd address {originalAddress:X8},{value:X2} {ChipRegs.Name(address)}");
				value &= 0xff;
				value |= value << 8;
				Write(insaddr, address, value, Size.Word);
				return;

				/*
	If AGA (or maybe any 68020+ hardware?)
	- if odd address: 00xx is written to even address
	- if even address: xxxx is written. (duplicated)

	If "custom byte write bug":
	- if odd address: 00xx is written to even address.
	- if even address: xx00 is written.
				*/

				//logger.LogTrace($"Custom write to byte {originalAddress:X8}");
				if ((originalAddress & 1) != 0)
					Write(insaddr, address, value, Size.Word);
				else
					Write(insaddr, address, value << 8, Size.Word);
				return;
			}


			if (size == Size.Long)
			{
				//logger.LogTrace($"Custom write to long {address:X8}");
				Write(insaddr, address, value >> 16, Size.Word);
				Write(insaddr, address + 2, value, Size.Word);
				return;
			}

			int reg = REG(address);

			switch (address)
			{
				case ChipRegs.DMACON:
					dma.Write(insaddr, address, (ushort)value);
					break;
				case ChipRegs.DMACONR:
					break;
				case ChipRegs.INTENA:
					//if ((value & 0x2000) != 0) logger.LogTrace($"INTENA {value:X4} @ {insaddr:X8}");
					{
						ushort prevIntena = intena;

						if ((value & 0x8000) != 0)
							intena |= (ushort)value;
						else
							intena &= (ushort)~value;

						//if (((prevIntena ^ intena) & 0x0020) != 0)
						//	logger.LogTrace($"VERTB {((intena & 0x0020) != 0 ? "on" : "off")} @ {insaddr:X8}");

						audio.WriteINTENA((ushort)(intena & 0x7fff));

						interrupt.SetPaulaInterruptLevel((uint)intreq & 0x7fff, (uint)intena & 0x7fff);
						break;
					}

				case ChipRegs.INTENAR:
					break;
				case ChipRegs.INTREQ:
					if ((value & 0x8000) != 0)
						intreq |= (ushort)value;
					else
						intreq &= (ushort)~value;

					//if ((value & 0x0002) != 0)
					//	logger.LogTrace($"DSKBLK set {((intreq & 0x0002) != 0 ? "on" : "off")} @ {insaddr:X8}");

					audio.WriteINTREQ((ushort)(intreq & 0x7fff));
					serial.WriteINTREQ((ushort)(intreq & 0x7fff));

					interrupt.SetPaulaInterruptLevel((uint)intreq & 0x7fff, (uint)intena & 0x7fff);
					break;
				case ChipRegs.INTREQR:
					break;
				case ChipRegs.LISAID when settings.ChipSet == ChipSet.AGA:
					break;
				case ChipRegs.VPOSR:
				case ChipRegs.VHPOSR:
					break;
				case >= ChipRegs.DDFSTRT and <= ChipRegs.DDFSTOP:
				case >= ChipRegs.BPL1PTH and <= ChipRegs.BPL8PTL:
				case ChipRegs.BPL1MOD:
				case ChipRegs.BPL2MOD:
				case ChipRegs.SPR0PTL:
				case ChipRegs.SPR0PTH:
				case ChipRegs.SPR1PTL:
				case ChipRegs.SPR1PTH:
				case ChipRegs.SPR2PTL:
				case ChipRegs.SPR2PTH:
				case ChipRegs.SPR3PTL:
				case ChipRegs.SPR3PTH:
				case ChipRegs.SPR4PTL:
				case ChipRegs.SPR4PTH:
				case ChipRegs.SPR5PTL:
				case ChipRegs.SPR5PTH:
				case ChipRegs.SPR6PTL:
				case ChipRegs.SPR6PTH:
				case ChipRegs.SPR7PTL:
				case ChipRegs.SPR7PTH:
				case ChipRegs.VPOSW:
				case ChipRegs.VHPOSW:
				case ChipRegs.VTOTAL:
				case ChipRegs.VBSTRT:
				case ChipRegs.VBSTOP:
				case ChipRegs.HTOTAL:
				case ChipRegs.HBSTRT:
				case ChipRegs.HBSTOP:
				case ChipRegs.VSSTRT:
				case ChipRegs.VSSTOP:
				case ChipRegs.HSSTRT:
				case ChipRegs.HSSTOP:
				case ChipRegs.HCENTER:
				case ChipRegs.BEAMCON0:
					agnus.Write(insaddr, address, (ushort)value);
					break;
				case ChipRegs.SPR0CTL:
				case ChipRegs.SPR0POS:
				case ChipRegs.SPR1CTL:
				case ChipRegs.SPR1POS:
				case ChipRegs.SPR2CTL:
				case ChipRegs.SPR2POS:
				case ChipRegs.SPR3CTL:
				case ChipRegs.SPR3POS:
				case ChipRegs.SPR4CTL:
				case ChipRegs.SPR4POS:
				case ChipRegs.SPR5CTL:
				case ChipRegs.SPR5POS:
				case ChipRegs.SPR6CTL:
				case ChipRegs.SPR6POS:
				case ChipRegs.SPR7CTL:
				case ChipRegs.SPR7POS:
				case ChipRegs.DIWSTRT:
				case ChipRegs.DIWSTOP:
				case ChipRegs.DIWHIGH:
				case ChipRegs.FMODE:
					agnus.Write(insaddr, address, (ushort)value);
					denise.Write(insaddr, address, (ushort)value);
					break;
				case ChipRegs.BPLCON0:
					{
						agnus3CycleDelay.Write(insaddr, address, (ushort)value);
						denise.Write(insaddr, address, (ushort)value);
					}
					break;
				case ChipRegs.SPR0DATA:
				case ChipRegs.SPR0DATB:
				case ChipRegs.SPR1DATA:
				case ChipRegs.SPR1DATB:
				case ChipRegs.SPR2DATA:
				case ChipRegs.SPR2DATB:
				case ChipRegs.SPR3DATA:
				case ChipRegs.SPR3DATB:
				case ChipRegs.SPR4DATA:
				case ChipRegs.SPR4DATB:
				case ChipRegs.SPR5DATA:
				case ChipRegs.SPR5DATB:
				case ChipRegs.SPR6DATA:
				case ChipRegs.SPR6DATB:
				case ChipRegs.SPR7DATA:
				case ChipRegs.SPR7DATB:
				case ChipRegs.BPL1DAT:
				case ChipRegs.BPL2DAT:
				case ChipRegs.BPL3DAT:
				case ChipRegs.BPL4DAT:
				case ChipRegs.BPL5DAT:
				case ChipRegs.BPL6DAT:
				case ChipRegs.BPL7DAT:
				case ChipRegs.BPL8DAT:
				case ChipRegs.BPLCON1:
				case ChipRegs.BPLCON2:
				case ChipRegs.BPLCON3:
				case ChipRegs.BPLCON4:
				case ChipRegs.CLXCON:
				case ChipRegs.CLXCON2:
				case >= ChipRegs.COLOR00 and <= ChipRegs.COLOR31:
				case ChipRegs.STREQU:
				case ChipRegs.STRHOR:
				case ChipRegs.STRLONG:
				case ChipRegs.STRVBL:
					denise.Write(insaddr, address, (ushort)value);
					break;
				case >= ChipRegs.COP1LCH and <= ChipRegs.COPINS:
				case ChipRegs.COPCON:
					copper.Write(insaddr, address, (ushort)value);
					break;
				case >= ChipRegs.BLTCON0 and <= ChipRegs.BLTADAT:
				case ChipRegs.BLTDDAT:
					blitter.Write(insaddr, address, (ushort)value);
					break;
				case ChipRegs.ADKCON:
					diskDrives.Write(insaddr, address, (ushort)value);
					audio.Write(insaddr, address, (ushort)value);
					break;
				case ChipRegs.ADKCONR:
					break;
				case ChipRegs.DSKSYNC:
				case ChipRegs.DSKPTH:
				case ChipRegs.DSKPTL:
				case ChipRegs.DSKLEN:
				case ChipRegs.DSKDAT:
					diskDrives.Write(insaddr, address, (ushort)value);
					break;
				case ChipRegs.JOY0DAT:
				case ChipRegs.JOY1DAT:
				case ChipRegs.POTGO:
				case ChipRegs.POTGOR:
				case ChipRegs.POT0DAT:
				case ChipRegs.POT1DAT:
				case ChipRegs.JOYTEST:
					mouse.Write(insaddr, address, (ushort)value);
					break;
				case >= ChipRegs.AUD0LCH and <= ChipRegs.AUD3DAT:
					audio.Write(insaddr, address, (ushort)value);
					break;
				case ChipRegs.NO_OP:
					break;
				case ChipRegs.SERDAT:
				case ChipRegs.SERDATR:
				case ChipRegs.SERPER:
					serial.Write(insaddr, address, (ushort)value);
					break;
				case ChipRegs.BPLHMOD:
				case ChipRegs.SPRHPTH:
				case ChipRegs.SPRHPTL:
				case ChipRegs.BPLHPTH:
				case ChipRegs.BPLHPTL:
				case ChipRegs.SPRHSTRT:
				case ChipRegs.SPRHSTOP:
				case ChipRegs.BPLHSTRT:
				case ChipRegs.BPLHSTOP:
				case ChipRegs.SPRHDAT:
				case ChipRegs.BPLHDAT:
					logger.LogTrace($"W UHRES Not Supported {ChipRegs.Name(address)} {originalAddress:X8} {value:X4} {value.ToBin()} @{insaddr:X8}");
					break;

				case ChipRegs.HHPOSW:
					logger.LogTrace($"W DUAL Mode Not Supported {ChipRegs.Name(address)} {originalAddress:X8} {value:X4} {value.ToBin()} @{insaddr:X8}");
					break;

				default:
					if (originalAddress >> 12 == 0xdff)
						logger.LogTrace($"W UNMAPPED {ChipRegs.Name(address)} {originalAddress:X8} {value:X4} {value.ToBin()} @{insaddr:X8}");
					break;
			}
		}

		public void ImmediateWriteWide(uint address, ulong value)
		{
			uint originalAddress = address;
			address |= 0xdf0000;
			address &= 0xdffffe;

			if ((address >= ChipRegs.BPL1DAT && address <= ChipRegs.BPL8DAT) ||
				(address >= ChipRegs.SPR0POS && address <= ChipRegs.SPR7DATB))
				denise.WriteWide(address, value);
		}

		public uint ImmediateRead(uint insaddr, uint address, Size size)
		{
			return Read(insaddr, address, size);
		}

		public void ImmediateWrite(uint insaddr, uint address, uint value, Size size)
		{
			Write(insaddr, address, value, size);
		}

		public uint DebugChipsetRead(uint address, Size size)
		{
			if (size == Size.Long)
				return (DebugChipsetRead(address, Size.Word) << 16) | DebugChipsetRead(address + 2, Size.Word);

			if (size == Size.Byte)
				throw new ArgumentOutOfRangeException();

			switch (address)
			{
				case ChipRegs.DMACONR:
				case ChipRegs.DMACON:
					return dma.DebugChipsetRead(address, size);
				case ChipRegs.INTENA:
				case ChipRegs.INTENAR:
					return intena;
				case ChipRegs.INTREQ:
				case ChipRegs.INTREQR:
					return intreq;
				case >= ChipRegs.DDFSTRT and <= ChipRegs.DDFSTOP:
				case >= ChipRegs.BPL1PTH and <= ChipRegs.BPL8PTL:

				case ChipRegs.SPR0PTL:
				case ChipRegs.SPR0PTH:
				case ChipRegs.SPR1PTL:
				case ChipRegs.SPR1PTH:
				case ChipRegs.SPR2PTL:
				case ChipRegs.SPR2PTH:
				case ChipRegs.SPR3PTL:
				case ChipRegs.SPR3PTH:
				case ChipRegs.SPR4PTL:
				case ChipRegs.SPR4PTH:
				case ChipRegs.SPR5PTL:
				case ChipRegs.SPR5PTH:
				case ChipRegs.SPR6PTL:
				case ChipRegs.SPR6PTH:
				case ChipRegs.SPR7PTL:
				case ChipRegs.SPR7PTH:

				case ChipRegs.BPL1MOD:
				case ChipRegs.BPL2MOD:
				case ChipRegs.VPOSR:
				case ChipRegs.VHPOSR:
				case ChipRegs.VPOSW:
				case ChipRegs.VHPOSW:
				case ChipRegs.VTOTAL:
				case ChipRegs.VBSTRT:
				case ChipRegs.VBSTOP:
				case ChipRegs.HTOTAL:
				case ChipRegs.HBSTRT:
				case ChipRegs.HBSTOP:
				case ChipRegs.VSSTRT:
				case ChipRegs.VSSTOP:
				case ChipRegs.HSSTOP:
				case ChipRegs.HCENTER:
				case ChipRegs.BEAMCON0:

				case ChipRegs.DIWSTRT:
				case ChipRegs.DIWSTOP:
				case ChipRegs.DIWHIGH:
				case ChipRegs.BPLCON0:
				case ChipRegs.FMODE: return agnus.DebugChipsetRead(address, size);

				case >= ChipRegs.BPL1DAT and <= ChipRegs.SPR7DATB:
				case ChipRegs.BPLCON1:
				case ChipRegs.BPLCON2:
				case ChipRegs.BPLCON3:
				case ChipRegs.BPLCON4:
				case ChipRegs.CLXCON:
				case ChipRegs.CLXCON2:
				case ChipRegs.CLXDAT:
				case >= ChipRegs.COLOR00 and <= ChipRegs.COLOR31:
				case ChipRegs.STREQU:
				case ChipRegs.STRHOR:
				case ChipRegs.STRLONG:
				case ChipRegs.STRVBL: 
					return denise.DebugChipsetRead(address, size);
				case >= ChipRegs.COP1LCH and <= ChipRegs.COPINS:
				case ChipRegs.COPCON:
					return copper.DebugChipsetRead(address, size);
				case >= ChipRegs.BLTCON0 and < ChipRegs.SPRHDAT:
				case ChipRegs.BLTDDAT:
					return blitter.DebugChipsetRead(address, size);
				case ChipRegs.DSKSYNC:
				case ChipRegs.DSKDATR:
				case ChipRegs.DSKBYTR:
				case ChipRegs.DSKPTH:
				case ChipRegs.DSKPTL:
				case ChipRegs.DSKLEN:
				case ChipRegs.DSKDAT:
					return diskDrives.DebugChipsetRead(address, size);
				case ChipRegs.JOY0DAT:
				case ChipRegs.JOY1DAT:
				case ChipRegs.POTGO:
				case ChipRegs.POTGOR:
				case ChipRegs.POT0DAT:
				case ChipRegs.POT1DAT:
				case ChipRegs.JOYTEST:
					return mouse.DebugChipsetRead(address, size);
				case >= ChipRegs.AUD0LCH and <= ChipRegs.AUD3DAT:
					return audio.DebugChipsetRead(address, size);
				case ChipRegs.ADKCON:
				case ChipRegs.ADKCONR:
					return (ushort)(audio.DebugChipsetRead(address, size) | diskDrives.DebugChipsetRead(address, size));
				case ChipRegs.NO_OP:
					return 0;
				case ChipRegs.SERDATR:
				case ChipRegs.SERDAT:
				case ChipRegs.SERPER:
					return serial.DebugChipsetRead(address, size);
			}

			logger.LogTrace($"DR {ChipRegs.Name(address)}");
			return 0;
		}

		public void Save(JArray obj)
		{
			var cr = new JObject();
			cr["id"] = "chipregs";
			var deets = ChipRegs.GetPersistanceDetails()
							.Where(x => x.Name != "COPJMP1" && x.Name != "COPJMP2")
							.Where(x => x.Name != "DMACON" && x.Name != "INTENA" && x.Name != "ADKCON" && x.Name != "INTREQ")
							.Where(x => x.Name != "BLTSIZE" && x.Name != "BLTSIZH")
							.Where(x => x.Name != "LISAID");
			foreach (var reg in deets)
				cr.Add(reg.Name, (ushort)DebugChipsetRead(reg.Address, Size.Word));
			obj.Add(cr);
			agnus3CycleDelay.Save(obj);
		}

		public void Load(JObject obj)
		{
			if (!PersistenceManager.Is(obj, "chipregs")) return;
			obj.Remove("id");

			var deets = ChipRegs.GetPersistanceDetails().ToDictionary(x=>x.Name);
			foreach (var pair in obj)
			{
				//todo: really need to implement a DebugChipsetWrite(), since some of these
				//writes will just drop on the floor
				ushort value = ushort.Parse(pair.Value.ToString());
				if (pair.Key == "DMACONR")
					Write(0, ChipRegs.DMACON, (ushort)(value|0x8000), Size.Word);
				else if (pair.Key == "INTENAR")
					Write(0, ChipRegs.INTENA, (ushort)(value | 0x8000), Size.Word);
				else if (pair.Key == "INTREQR")
					Write(0, ChipRegs.INTREQ, (ushort)(value | 0x8000), Size.Word);
				else if (pair.Key == "ADKCONR")
					Write(0, ChipRegs.ADKCON, (ushort)(value | 0x8000), Size.Word);
				else if (pair.Key == "DIWHIGH")
				{   //already restored the side-effects of writing DIWHIGH, so if it's 0 it's unlikely to do anything
					if (value != 0) Write(0, ChipRegs.DIWHIGH, value, Size.Word);
				}
				else
					Write(0, deets[pair.Key].Address, value, Size.Word);
			}
			agnus3CycleDelay.Load(obj);
		}
	}

	public sealed class ContendedChips : Chips, IMemoryMappedDevice
	{
		public ContendedChips(IInterrupt interrupt, IDiskDrives diskDrives, IMouse mouse, ISerial serial, 
			IOptions<EmulationSettings> settings, ILogger<Chips> logger) : base(interrupt, diskDrives, mouse, serial, settings, logger)
		{
		}

		private uint contendedReads = 0;
		private uint contendedWrites = 0;

		public new uint Read(uint insaddr, uint address, Size size)
		{
			uint v = 0;

			if (size == Size.Long)
			{
				//contendedReads++;
				dma.ReadCPU(insaddr, CPUTarget.ChipReg, address, Size.Word);
				v = dma.ChipsetSync() << 16;
				size = Size.Word;
				address += 2;
			}

			contendedReads++;
			dma.ReadCPU(insaddr, CPUTarget.ChipReg, address, size);
			v |= dma.ChipsetSync();

			return v;
		}

		public new void Write(uint insaddr, uint address, uint value, Size size)
		{
			if (size == Size.Long)
			{
				contendedWrites++;
				dma.WriteCPU(insaddr, CPUTarget.ChipReg, address, (ushort)(value >> 16), Size.Word);
				dma.ChipsetSync();
				size = Size.Word;
				address += 2;
			}
			contendedWrites++;
			dma.WriteCPU(insaddr, CPUTarget.ChipReg, address, (ushort)value, size);
			dma.ChipsetSync();
		}

	}

	public interface IPipelineDelay : IEmulate, ICustomWrite, IStatePersister { }

	public sealed class PipelineDelay : IPipelineDelay
	{
		private struct DelayedWriteItem
		{
			public uint insaddr;
			public uint address;
			public ushort value;
			public bool active;
		}

		[Persist]
		private readonly DelayedWriteItem[] delayedWrites;
		private readonly ICustomWrite writer;
		private readonly int delay;
		[Persist]
		private int writeIndex = 0;

		public PipelineDelay(int delay, ICustomWrite writer)
		{
			delayedWrites = new DelayedWriteItem[delay];
			this.writer = writer;
			this.delay = delay;
		}

		public void Write(uint insaddr, uint address, ushort value)
		{
			delayedWrites[writeIndex].insaddr = insaddr;
			delayedWrites[writeIndex].address = address;
			delayedWrites[writeIndex].value = value;
			delayedWrites[writeIndex].active = true;
		}

		public void Emulate()
		{
			writeIndex = (writeIndex + 1) % delay;

			ref DelayedWriteItem item = ref delayedWrites[writeIndex];
			if (!item.active) return;

			writer.Write(item.insaddr, item.address, item.value);
			item.active = false;
		}

		public void Reset()
		{
			Array.Clear(delayedWrites);
		}

		public void Save(JArray obj)
		{
			var jo = PersistenceManager.ToJObject(this, "agnus3");
			obj.Add(jo);
		}

		public void Load(JObject obj)
		{
			//PersistenceManager.FromJObject(this, (JObject)obj["agnus3"]);
			for (int i = 0; i < delay; i++)
				Emulate();
		}
	}
}
