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
using System.IO;

/*
	Copyright 2020-2026 James Shaw. All Rights Reserved.
*/

namespace Jammy.Core.Custom
{
	public sealed class Blitter : IBlitter, IDebugKeys
	{
		private readonly IInterrupt interrupt;
		private readonly IChipRAM chipRam;
		private readonly IDMA dma;
		private readonly ILogger logger;
		private BlitterMode blitterMode;
		private BlitterMode lineMode;

		public Blitter(IInterrupt interrupt, IChipRAM chipRam, IDMA dma, IOptions<EmulationSettings> settings,
			ILogger<Blitter> logger)
		{
			this.interrupt = interrupt;
			this.chipRam = chipRam;
			this.dma = dma;
			this.logger = logger;
			this.blitterMode = this.lineMode = settings.Value.BlitterMode;
			PreComputeFill();
		}

		private bool blitterLog = false;
		private bool blitterDump = false;

		public void DebugKeyDown(int obj)
		{
			if (obj == (int)VK.VK_F4) BlitMode();
			if (obj == (int)VK.VK_F2) LineMode();
		}

		public void DebugKeyUp(int obj) { }

		private void Logging(bool enabled) { blitterLog = enabled; }
		private void Dumping(bool enabled) { blitterDump = enabled; }
		private void BlitMode()
		{
			if (blitterMode == BlitterMode.Immediate) blitterMode = BlitterMode.Synchronous;
			else blitterMode = BlitterMode.Immediate;
			logger.LogTrace($"BlitMode {blitterMode}");
		}
		private void LineMode()
		{
			if (lineMode == BlitterMode.Immediate) lineMode = BlitterMode.Synchronous;
			else lineMode = BlitterMode.Immediate;
			logger.LogTrace($"LineMode {lineMode}");
		}

		private enum BlitterState
		{
			Idle,

			BlitStartUp1,
			BlitStartUp2,
			BlitA,
			BlitB,
			BlitX,
			BlitY,
			BlitEndOfWord,
			BlitDLast,
			BlitEnd,
			
			LineA,
			LineB,
			LineC,
			LineB2,
			LineMinterm,
			LineD,
			LineEndOfWord,
			LineEnd,

			ImmediateBlitInterruptDelay
		}

		[Persist]
		private BlitterState status = BlitterState.Idle;

		public void Emulate()
		{
			while (RunStateMachine()) ;

			//var currentState = status;
			//while (RunStateMachine()) ;
			//if (currentState != status)
			//	logger.LogTrace($"{currentState}->{status}");

			//test the blitter state machine by running it to completion immediately
			//while (status != BlitterState.Idle)
			//{
			//	RunStateMachine();
			//	if (memory.IsWaitingForDMA(DMASource.Blitter))
			//		memory.DebugExecuteDMAActivity(DMASource.Blitter);
			//}
		}

		private bool RunStateMachine()
		{
			if (status == BlitterState.Idle) return false;

			if (dma.IsWaitingForDMA(DMASource.Blitter)) return false;

			//Trying to follow
			//Blitter hidden details from chip schematics
			//https://eab.abime.net/showthread.php?t=104887

			switch (status)
			{
				case BlitterState.BlitStartUp1: return BlitStartUp1();
				case BlitterState.BlitStartUp2: return BlitStartUp2();
				case BlitterState.BlitA: return BlitA();
				case BlitterState.BlitB: return BlitB();
				case BlitterState.BlitX: return BlitX();
				case BlitterState.BlitY: return BlitY();
				case BlitterState.BlitEndOfWord: return BlitEndOfWord();
				case BlitterState.BlitDLast: return BlitDLast();
				case BlitterState.BlitEnd: return BlitEnd();

				case BlitterState.LineA: return LineA();
				case BlitterState.LineB: return LineB();
				case BlitterState.LineC: return LineC();
				case BlitterState.LineMinterm: return LineMinterm();
				case BlitterState.LineB2: return LineB2();
				case BlitterState.LineD: return LineD();
				case BlitterState.LineEndOfWord: return LineEndOfWord();
				case BlitterState.LineEnd: return LineEnd();

				case BlitterState.ImmediateBlitInterruptDelay: return BlitterInterruptDelay();
			}

			throw new ArgumentOutOfRangeException();
		}

		public bool IsIdle()
		{
			return status == BlitterState.Idle;
		}

		public void Reset()
		{
			bltapt = 0;
			bltbpt = 0;
			bltcpt = 0;
			bltdpt = 0;

			bltamod = 0;
			bltbmod = 0;
			bltcmod = 0;
			bltdmod = 0;

			bltadat = 0;
			bltbdat = 0;
			bltcdat = 0;
			bltddat = 0;

			bltafwm = 0;
			bltalwm = 0;

			bltsize = 0;
			bltsizv = 0;
			bltsizh = 0;

			bltcon0 = 0;
			bltcon1 = 0;

			status = BlitterState.Idle;
		}

		public ushort Read(uint insaddr, uint address)
		{
			ushort value = 0;
			if (address == ChipRegs.BLTDDAT) value = (ushort)bltddat;
			return value;
		}

		private uint bltapt;
		private uint bltbpt;
		private uint bltcpt;
		private uint bltdpt;

		private uint bltamod;
		private uint bltbmod;
		private uint bltcmod;
		private uint bltdmod;

		private uint bltadat;
		private uint bltbdat;
		private uint bltcdat;
		private uint bltddat;

		private uint bltafwm;
		private uint bltalwm;

		private uint bltsize;
		private uint bltsizv;
		private uint bltsizh;

		private uint bltcon0;
		private uint bltcon1;

		public void Write(uint insaddr, uint address, ushort value)
		{
			//logger.LogTrace($"W {ChipRegs.Name(address)} {value:X4} @{insaddr:X8}");

			switch (address)
			{
				case ChipRegs.BLTCON0: bltcon0 = value; ashift = (int)(bltcon0>>12); break;
				case ChipRegs.BLTCON1: bltcon1 = value; bshift = (int)(bltcon1>>12); break;

				case ChipRegs.BLTAFWM: bltafwm = value; break;
				case ChipRegs.BLTALWM: bltalwm = value; break;

				case ChipRegs.BLTCPTH: bltcpt = ((bltcpt & 0x0000ffff) | ((uint)(value & 0x1f) << 16)); break;
				case ChipRegs.BLTCPTL: bltcpt = ((bltcpt & 0xffff0000) | (uint)(value & 0xfffe)); break;
				case ChipRegs.BLTBPTH: bltbpt = ((bltbpt & 0x0000ffff) | ((uint)(value & 0X1f) << 16)); break;
				case ChipRegs.BLTBPTL: bltbpt = ((bltbpt & 0xffff0000) | (uint)(value & 0xfffe)); break;
				case ChipRegs.BLTAPTH: bltapt = ((bltapt & 0x0000ffff) | ((uint)(value & 0x1f) << 16)); break;
				case ChipRegs.BLTAPTL: bltapt = ((bltapt & 0xffff0000) | (uint)(value & 0xfffe)); break;
				case ChipRegs.BLTDPTH: bltdpt = ((bltdpt & 0x0000ffff) | ((uint)(value & 0x1f) << 16)); break;
				case ChipRegs.BLTDPTL: bltdpt = ((bltdpt & 0xffff0000) | (uint)(value & 0xfffe)); break;

				case ChipRegs.BLTSIZE:
					bltsize = value;
					BlitSmall(insaddr);
					break;

				case ChipRegs.BLTCON0L: bltcon0 = (bltcon0 & 0x0000ff00) | ((uint)value & 0x000000ff); break;

				case ChipRegs.BLTSIZV: bltsizv = value; break;

				case ChipRegs.BLTSIZH:
					bltsizh = value;
					BlitBig(insaddr);
					break;

				case ChipRegs.BLTCMOD: bltcmod = (uint)(short)value & 0xfffffffe; break;
				case ChipRegs.BLTBMOD: bltbmod = (uint)(short)value & 0xfffffffe; break;
				case ChipRegs.BLTAMOD: bltamod = (uint)(short)value & 0xfffffffe; break;
				case ChipRegs.BLTDMOD: bltdmod = (uint)(short)value & 0xfffffffe; break;

				case ChipRegs.BLTCDAT: bltcdat = value; break;
				case ChipRegs.BLTBDAT: bltbdat = value; BReady(); break;
				case ChipRegs.BLTADAT: bltadat = value; break;
				case ChipRegs.BLTDDAT: bltddat = value; break;
			}
		}

		//TextWriter tw;
		private void BlitSmall(uint insaddr)
		{
			if (blitterLog)
				WriteBlitterState();

			ushort dmacon = dma.ReadDMACON();
			if ((dmacon & (1<<14)) != 0 || status != BlitterState.Idle)
				logger.LogTrace($"Previous blit not finished {((dmacon & (1<<14))!=0?"BBUSY":"~BBUSY")} {status}");

			if ((bltcon1 & (uint)BLTCON1.LINE) != 0)
			{
				//tw = File.CreateText($"bline-{DateTime.Now:HHmmss-fff}");
				Line(insaddr);
				return;
			}

			uint h = bltsize & 0x3f;
			uint v = bltsize >> 6;

			if (h == 0) h = 64;
			if (v == 0) v = 1024;

			if (blitterDump)
				DumpBlitterState(insaddr,h,v);

			Blit(insaddr, h, v);
		}

		private void BlitBig(uint insaddr)
		{
			if (blitterLog)
				WriteBlitterState();

			ushort dmacon = dma.ReadDMACON();
			if ((dmacon & (1 << 14)) != 0 || status != BlitterState.Idle)
				logger.LogTrace($"Previous blit not finished {((dmacon & (1 << 14)) != 0 ? "BBUSY" : "~BBUSY")} {status}");

			if ((bltcon1 & 1) != 0)
			{
				Line(insaddr);
				return;
			}

			uint h = bltsizh & 0x07ff;
			uint v = bltsizv & 0x7fff;

			if (h == 0) h = 2048;
			if (v == 0) v = 32768;

			if (blitterDump)
				DumpBlitterState(insaddr,h, v);

			Blit(insaddr, h, v);
		}

		private struct Writecache
		{
			public uint Address;
			public ushort Value;
		}
		private Writecache writecache;
		private const uint NO_WRITECACHE = 0xffffffff;

		private bool DelayedWrite()
		{
			if (writecache.Address == NO_WRITECACHE) return true;
			dma.WriteChip(DMASource.Blitter, writecache.Address, DMA.BLTEN, writecache.Value, Size.Word);
			return false;
		}

		private void DelayedWriteImmediate(uint insaddr)
		{
			if (writecache.Address == NO_WRITECACHE) return;
			chipRam.ImmediateWrite(insaddr, writecache.Address, writecache.Value, Size.Word);
		}

		private bool DelayedWrite(uint address, ushort value)
		{
			bool x = DelayedWrite();
			writecache.Address = address;
			writecache.Value = value;
			return x;
		}

		private void DelayedWriteImmediate(uint insaddr, uint address, ushort value)
		{
			DelayedWriteImmediate(insaddr);
			writecache.Address = address;
			writecache.Value = value;
		}

		private void ClearDelayedWrite()
		{
			writecache.Address = NO_WRITECACHE;
		}

		private void Blit(uint insaddr, uint h, uint v)
		{
			blitWidth = h;
			blitHeight = v;

			ushort dmacon = dma.ReadDMACON();
			if ((dmacon & (1 << 6)) == 0)
				logger.LogTrace($"BLTEN is off! @{insaddr:X8}");
			if ((dmacon & (1 << 9)) == 0)
				logger.LogTrace($"DMAEN is off! @{insaddr:X8}");

			if (blitterMode == BlitterMode.Immediate)
				BlitImmediate(insaddr, blitWidth, blitHeight);
			else
				BeginBlit();
		}

		private bool BeginBlit()
		{
			dma.ClearWaitingForDMA(DMASource.Blitter);

			//set blitter busy in DMACON
			//custom.Write(0, ChipRegs.DMACON, 0x8000 + (1u << 14), Size.Word);
			//set BBUSY and BZERO
			dma.WriteDMACON(0x8000 + (1 << 14) + (1 << 13));

			ClearDelayedWrite();

			fci = bltcon1 & (1u << 2);

			//ashift = (int)(bltcon0 >> 12);
			//bshift = (int)(bltcon1 >> 12);

			bltzero = 0;
			w = h = 0;

			bltabits = bltbbits = 0;

			status = BlitterState.BlitStartUp1;
			return false;
		}

		[Persist]
		private uint bltabits;
		[Persist]
		private uint bltbbits;
		[Persist]
		private uint fci;
		[Persist]
		private int ashift;
		[Persist]
		private int bshift;
		[Persist]
		private uint bltzero;

		[Persist]
		private uint w, h;
		[Persist]
		private uint blitWidth, blitHeight;
		[Persist]
		private uint s_bltadat, s_bltbdat;

		private readonly char[] cadence = new char[4];

		//eat a DMA slot
		private bool BlitStartUp1()
		{
			status = BlitterState.BlitStartUp2;
			return false;
		}

		//eat a DMA slot
		private bool BlitStartUp2()
		{
			status = BlitterState.BlitA;
			return false;
		}

		private enum BLTCON0 : uint
		{
			USEA = 1<<11,
			USEB = 1<<10,
			USEC = 1<<9,
			USED = 1<<8,
		}

		private enum BLTCON1 : uint
		{
			DOFF = 1<<7,

			//line mode
			SIGN = 1<<6,
			OVF = 1<<5,
			SUD = 1<<4,
			SUL = 1<<3,
			AUL = 1<<2,
			SING = 1<<1,

			//blit mode
			EFE = 1<<4,
			IFE = 1<<3,
			FCI = 1<<2,
			DESC = 1<<1,

			LINE = 1<<0,
		}

		//Read A if needed.
		//A cycle is always used.
		private bool BlitA()
		{
			//B also disabled, go straight to afterwards
			if ((bltcon0 & (uint)BLTCON0.USEB) == 0)
			{	status = BlitterState.BlitX; cadence[1] = '-'; }
			else
				status = BlitterState.BlitB;

			if ((bltcon0 & (uint)BLTCON0.USEA) == 0)
			{
				cadence[0] = '.';
				//idle this slot
				return false;
			}

			cadence[0] = 'Á';
			dma.ReadReg(DMASource.Blitter, bltapt, DMA.BLTEN, Size.Word, ChipRegs.BLTADAT);
			return false;
		}

		private bool BlitB()
		{
			status = BlitterState.BlitX;

			cadence[1] = 'B';
			dma.ReadReg(DMASource.Blitter, bltbpt, DMA.BLTEN, Size.Word, ChipRegs.BLTBDAT);
			return false;
		}

		private void AReady()
		{
			s_bltadat = bltadat;

			if (w == 0) s_bltadat &= bltafwm;
			if (w == blitWidth - 1) s_bltadat &= bltalwm;

			if ((bltcon1 & (1u << 1)) != 0)
			{
				s_bltadat <<= ashift; // 0000000000000111:1111111111111000, say ash = 3
				s_bltadat |= bltabits; // 0000000000000111:1111111111111aaa
				bltabits = s_bltadat >> 16; // 0000000000000000:0000000000000111
				s_bltadat &= 0xffff; // 0000000000000000:1111111111111aaa
			}
			else
			{
				s_bltadat <<= (16 - ashift); // 0001111111111111:1110000000000000
				s_bltadat |= bltabits; // aaa1111111111111:1110000000000000
				bltabits = s_bltadat << 16; // 1110000000000000:0000000000000000
				s_bltadat >>= 16; // 0000000000000000:aaa1111111111111
			}
		}

		private void BReady()
		{
			s_bltbdat = bltbdat;

			if ((bltcon1 & (1u << 1)) != 0)
			{
				s_bltbdat <<= bshift;
				s_bltbdat |= bltbbits;
				bltbbits = s_bltbdat >> 16;
				s_bltbdat &= 0xffff;
			}
			else
			{
				s_bltbdat <<= (16 - bshift);
				s_bltbdat |= bltbbits;
				bltbbits = s_bltbdat << 16;
				s_bltbdat >>= 16;
			}
		}

		private void Minterm()
		{
			AReady();
			bltddat = 0;
			if ((bltcon0 & 0x01) != 0) bltddat |= ~s_bltadat & ~s_bltbdat & ~bltcdat & 0xffff;
			if ((bltcon0 & 0x02) != 0) bltddat |= ~s_bltadat & ~s_bltbdat & bltcdat;
			if ((bltcon0 & 0x04) != 0) bltddat |= ~s_bltadat & s_bltbdat & ~bltcdat;
			if ((bltcon0 & 0x08) != 0) bltddat |= ~s_bltadat & s_bltbdat & bltcdat;
			if ((bltcon0 & 0x10) != 0) bltddat |= s_bltadat & ~s_bltbdat & ~bltcdat;
			if ((bltcon0 & 0x20) != 0) bltddat |= s_bltadat & ~s_bltbdat & bltcdat;
			if ((bltcon0 & 0x40) != 0) bltddat |= s_bltadat & s_bltbdat & ~bltcdat;
			if ((bltcon0 & 0x80) != 0) bltddat |= s_bltadat & s_bltbdat & bltcdat;
		}

		//Read C if needed, Fill if needed, else D
		private bool BlitX()
		{
			bool useC = (bltcon0 & (uint)BLTCON0.USEC) != 0;
			bool useD = (bltcon0 & (uint)BLTCON0.USED) != 0;
			bool useFill = IsFillEnabled();

			if ((useC|useFill) & useD)
				status = BlitterState.BlitY;
			else
			{ status = BlitterState.BlitEndOfWord; cadence[3] = '-'; }

			if (!useC && !useD)
			{
				//idle this slot
				cadence[2] = '.';
				return false;
			}

			if (useC)
			{
				cadence[2] = 'C';
				dma.ReadReg(DMASource.Blitter, bltcpt, DMA.BLTEN, Size.Word, ChipRegs.BLTCDAT);
				return false;
			}
			else if (!useFill)
			{
				cadence[2] = 'D';
				Minterm();
				Fill();

				if ((bltcon1 & (uint)BLTCON1.DOFF) != 0)
					dma.NeedsDMA(DMASource.Blitter, DMA.BLTEN);
				else
					DelayedWrite(bltdpt, (ushort)bltddat);

				return false;
			}
			cadence[2] = 'f';
			return false;
		}

		private bool BlitY()
		{
			status = BlitterState.BlitEndOfWord;

			cadence[3] = 'D';

			Minterm();
			Fill();

			if ((bltcon1 & (uint)BLTCON1.DOFF) != 0)
				dma.NeedsDMA(DMASource.Blitter, DMA.BLTEN);
			else
				DelayedWrite(bltdpt, (ushort)bltddat);

			return false;
		}

		private readonly string[] cadences = [
		".-.-",//none
		".-D-",//D   
		".-C-",//C   
		".-CD",//CD  
		".B.-",//B   
		".BD-",//BD  
		".BC-",//BC  
		".BCD",//BCD 
		"A-.-",//A   
		"A-D-",//AD  
		"A-C-",//AC  
		"A-CD",//ACD 
		"AB.-",//AB  
		"ABD-",//ABD 
		"ABC-",//ABC 
		"ABCD"];//ABCD

		private readonly string[] cadencesF = [
		".-.-",//none
		".-fD",//D   
		".-C-",//C   
		".-CD",//CD  
		".B.-",//B   
		".BfD",//BD  
		".BC-",//BC  
		".BCD",//BCD 
		"A-.-",//A   
		"A-fD",//AD  
		"A-C-",//AC  
		"A-CD",//ACD 
		"AB.-",//AB  
		"ABfD",//ABD 
		"ABC-",//ABC 
		"ABCD"];//ABCD

		private readonly char[] last = new char[4]; 
		private bool BlitEndOfWord()
		{
			/*
			bool dirty = false;
			for (int i = 0; i < 4; i++)
			{
				dirty |= (last[i] != cadence[i]);
				last[i] = cadence[i];
			}
			if (dirty)
			{ 
				if (IsFillEnabled())
					logger.LogTrace($"{cadence[0]}{cadence[1]}{cadence[2]}{cadence[3]} {cadencesF[(bltcon0 >> 8) & 0xf]}");
				else
					logger.LogTrace($"{cadence[0]}{cadence[1]}{cadence[2]}{cadence[3]} {cadences[(bltcon0 >> 8) & 0xf]}");
			}
			*/

			bltzero |= bltddat;

			if ((bltcon1 & (1u << 1)) != 0)
			{
				if ((bltcon0 & (1u << 11)) != 0) bltapt -= 2;
				if ((bltcon0 & (1u << 10)) != 0) bltbpt -= 2;
				if ((bltcon0 & (1u << 9)) != 0) bltcpt -= 2;
				if ((bltcon0 & (1u << 8)) != 0) bltdpt -= 2;
			}
			else
			{
				if ((bltcon0 & (1u << 11)) != 0) bltapt += 2;
				if ((bltcon0 & (1u << 10)) != 0) bltbpt += 2;
				if ((bltcon0 & (1u << 9)) != 0) bltcpt += 2;
				if ((bltcon0 & (1u << 8)) != 0) bltdpt += 2;
			}

			w++;
			if (w != blitWidth)
			{
				status = BlitterState.BlitA;
				return true;
			}

			if ((bltcon1 & (1u << 1)) != 0)
			{
				if ((bltcon0 & (1u << 11)) != 0) bltapt -= bltamod;
				if ((bltcon0 & (1u << 10)) != 0) bltbpt -= bltbmod;
				if ((bltcon0 & (1u << 9)) != 0) bltcpt -= bltcmod;
				if ((bltcon0 & (1u << 8)) != 0) bltdpt -= bltdmod;
			}
			else
			{
				if ((bltcon0 & (1u << 11)) != 0) bltapt += bltamod;
				if ((bltcon0 & (1u << 10)) != 0) bltbpt += bltbmod;
				if ((bltcon0 & (1u << 9)) != 0) bltcpt += bltcmod;
				if ((bltcon0 & (1u << 8)) != 0) bltdpt += bltdmod;
			}

			//reset carry
			bltcon1 &= ~(1u << 2);
			bltcon1 |= fci;

			w = 0;
			h++;
			if (h != blitHeight)
			{
				status = BlitterState.BlitA;
				return true;
			}

			status = BlitterState.BlitDLast;
			return true;
		}

		private bool BlitDLast()
		{
			status = BlitterState.BlitEnd;
			return DelayedWrite();
		}

		private bool BlitEnd()
		{
			ushort dmacon = 1 << 14;

			//clear BZERO
			if (bltzero != 0)
				dmacon |= 1 << 13;

			//disable blitter busy in DMACON
			dma.WriteDMACON(dmacon);

			//write blitter interrupt bit to INTREQ, trigger blitter done
			interrupt.AssertInterrupt(Types.Interrupt.BLIT);

			status = BlitterState.Idle;
			return false;
		}

		//todo: is this faster? it's a bit of a cache smasher
		private readonly uint[][] fills = [new uint[65536], new uint[65536], new uint[65536], new uint[65536]];
		private void PreComputeFill()
		{
			for (uint i = 0; i <= 0xffff; i++)
			{
				bltddat = i;
				bltcon1 = (1 << 3) | (1 << 1);
				FillInline();
				fills[0][i] = bltddat | ((bltcon1 & (1 << 2)) << 16);
			}
			for (uint i = 0; i <= 0xffff; i++)
			{
				bltddat = i;
				bltcon1 = (1 << 3) | (1 << 2) | (1 << 1);
				FillInline();
				fills[2][i] = bltddat | ((bltcon1 & (1 << 2)) << 16);
			}
			for (uint i = 0; i <= 0xffff; i++)
			{
				bltddat = i;
				bltcon1 = (2 << 3) | (1 << 1);
				FillInline();
				fills[1][i] = bltddat | ((bltcon1 & (1 << 2)) << 16);
			}
			for (uint i = 0; i <= 0xffff; i++)
			{
				bltddat = i;
				bltcon1 = (2 << 3) | (1 << 2) | (1 << 1);
				FillInline();
				fills[3][i] = bltddat | ((bltcon1 & (1 << 2)) << 16);
			}
		}

		private bool IsFillEnabled()
		{
			uint mode = (bltcon1 >> 3) & 3;
			//descending mode and one of the fill modes must be set
			//if (mode == 0 || (bltcon1 & (1 << 1)) == 0) return false;
			if (mode == 0) return false;
			return true;
		}

		private void Fill()
		{
			uint mode = (bltcon1 >> 3) & 3;
			//descending mode and one of the fill modes must be set
			//if (mode == 0 || (bltcon1 & (1 << 1)) == 0) return;
			if (mode == 0) return;

			//hack: what to do if both EFE and IFE set? Let's choose EFE
			if (mode == 3) mode = 2;

			mode--;
			mode |= (bltcon1 & (1 << 2))>>1;

			uint tmp = fills[mode][bltddat];
			bltcon1 &= ~(1u << 2);
			bltcon1 |= tmp >> 16;
			bltddat = (ushort)tmp;
		}

		//pre-compute fills
		private void FillInline()
		{
			uint mode = (bltcon1 >> 3) & 3;
			//descending mode and one of the fill modes must be set
			//if (mode ==0 || (bltcon1&(1<<1))==0) return;
			if (mode == 0) return;

			//hack: what to do if both EFE and IFE set? Let's choose EFE
			if (mode == 3) mode = 2;

			//carry in
			bool inside = (bltcon1&(1<<2))!=0;
			if (mode == 1)
			{
				//inclusive fill
				uint obltddat = bltddat;
				for (uint b = 1; b <= 0x8000; b <<= 1)
				{
					bool bit = (b & obltddat) != 0;
					if (!inside && bit)
						inside = true;
					else if (inside && bit)
						inside = false;
					if (inside)
						bltddat |= b;
				}
				//update carry
				bltcon1 &= ~(1u << 2);
				if (inside) bltcon1 |= 1 << 2;
			}
			else if (mode == 2)
			{
				//exclusive fill
				uint obltddat = bltddat;
				for (uint b = 1; b <= 0x8000; b <<= 1)
				{
					bool bit = (b & obltddat) != 0;
					if (!inside && bit)
					{
						inside = true;
					}
					else if (inside && bit)
					{
						inside = false;
						bltddat &= ~b;
						continue;
					}

					if (inside)
						bltddat |= b;
				}
				//update carry
				bltcon1 &= ~(1u << 2);
				if (inside) bltcon1 |= 1 << 2;
			} 
		}

		private void Line(uint insaddr)
		{
			if (blitterDump)
				DumpBlitterState(insaddr, bltsize>>6);

			if (lineMode == BlitterMode.Immediate)
				LineImmediate(insaddr);
			else
				LineBegin();
		}

		[Persist]
		private int length;
		[Persist]
		private bool writeBit;
		[Persist]
		private int x0;
		[Persist]
		private uint dmx;
		[Persist]
		private uint dmy;
		[Persist]
		private bool sign;
		[Persist]
		private int sx, sy;
		[Persist]
		private int ror;

		private bool LineBegin()
		{
			dma.ClearWaitingForDMA(DMASource.Blitter);

			sign = (bltcon1 & (uint)BLTCON1.SIGN) != 0;
			x0 = (int)(bltcon0 >> 12);
			ror = (int)(bltcon1 >> 12);
			length = (int)(bltsize >> 6);
			
			//todo: should be maximum length line
			if (length == 0)
			{
				interrupt.AssertInterrupt(Types.Interrupt.BLIT);
				return false;
			}

			dmx = ((bltcon1 & (uint)BLTCON1.SUL) != 0) ? (uint)-bltcmod : bltcmod;
			dmy = ((bltcon1 & (uint)BLTCON1.AUL) != 0) ? (uint)-bltcmod : bltcmod;

			sx = ((bltcon1 & (uint)BLTCON1.AUL) != 0) ? -1 : 1;
			sy = ((bltcon1 & (uint)BLTCON1.SUL) != 0) ? -1 : 1;

			bltzero = 0;

			//set BBUSY and BZERO
			dma.WriteDMACON(0x8000 + (1 << 14) + (1 << 13));

			writeBit = true;

			status = BlitterState.LineA;
			return false;
		}

		//-C-D
		//or
		//-BC-BD (B is read twice)
		private bool LineA()
		{
			//A always idle
			status = BlitterState.LineB;
			return false;
		}

		private bool LineB()
		{
			status = BlitterState.LineC;

			//if USEB is off, then it's -C-D, else if -BC-BD
			if ((bltcon0 & (uint)BLTCON0.USEB) == 0) return true;//B is off, keep going

			dma.ReadReg(DMASource.Blitter, bltbpt, DMA.BLTEN, Size.Word, ChipRegs.BLTBDAT);
			return false;
		}

		private bool LineC()
		{
			status = BlitterState.LineMinterm;

			//todo: can C even be off?
			if ((bltcon0 & (uint)BLTCON0.USEC) == 0)
				return false;

			dma.ReadReg(DMASource.Blitter, bltcpt, DMA.BLTEN, Size.Word, ChipRegs.BLTCDAT);
			return false;
		}

		private bool LineMinterm()
		{
			uint bltadatsh = (ushort)((bltadat & bltafwm) >> x0);
			uint bltbdatror = (ushort)(((bltbdat << 16) | bltbdat) >> ror);
			if (ror-- == 0) ror = 15;

			bltbdatror = (bltbdatror & 1) != 0 ? 0xffffu : 0;

			bltddat = 0;
			if ((bltcon0 & 0x01) != 0) bltddat |= ~bltadatsh & ~bltbdatror & ~bltcdat & 0xffff;
			if ((bltcon0 & 0x02) != 0) bltddat |= ~bltadatsh & ~bltbdatror & bltcdat;
			if ((bltcon0 & 0x04) != 0) bltddat |= ~bltadatsh & bltbdatror & ~bltcdat;
			if ((bltcon0 & 0x08) != 0) bltddat |= ~bltadatsh & bltbdatror & bltcdat;
			if ((bltcon0 & 0x10) != 0) bltddat |= bltadatsh & ~bltbdatror & ~bltcdat;
			if ((bltcon0 & 0x20) != 0) bltddat |= bltadatsh & ~bltbdatror & bltcdat;
			if ((bltcon0 & 0x40) != 0) bltddat |= bltadatsh & bltbdatror & ~bltcdat;
			if ((bltcon0 & 0x80) != 0) bltddat |= bltadatsh & bltbdatror & bltcdat;

			status = BlitterState.LineB2;

			return false;//always idle
		}

		private bool LineB2()
		{
			status = BlitterState.LineD;

			//if USEB is off, then it's -C-D, else if -BC-BD
			if ((bltcon0 & (uint)BLTCON0.USEB) == 0) return true;//B is off, keep going

			dma.ReadReg(DMASource.Blitter, bltbpt, DMA.BLTEN, Size.Word, ChipRegs.BLTBDAT);
			bltbpt += bltbmod;

			return false;
		}

		private bool LineD()
		{
			status = BlitterState.LineEndOfWord;

			//oddly, USEC must be checked, not USED
			if ((bltcon0 & (uint)BLTCON0.USEC) != 0)
			{
				if (writeBit)
				{
					if ((bltcon1 & (uint)BLTCON1.SING) != 0) writeBit = false;

					if ((bltcon1 & (uint)BLTCON1.DOFF) == 0)
						dma.WriteChip(DMASource.Blitter, bltdpt, DMA.BLTEN, (ushort)bltddat, Size.Word);
					else
						dma.NeedsDMA(DMASource.Blitter, DMA.BLTEN);
					return false;
				}
			}

			return false;
		}

		private bool LineEndOfWord()
		{
			bltzero |= bltddat;

			if ((bltcon1 & (uint)BLTCON1.SUD) != 0)
			{
				if (!sign)
				{
					bltcpt += dmx;
					writeBit = true;
				}

				x0 += sx;
				if (x0 >= 16) { x0 = 0; bltcpt += 2; }
				if (x0 < 0) { x0 = 15; bltcpt -= 2; }
			}
			else
			{
				if (!sign)
				{
					x0 += sy;
					if (x0 >= 16) { x0 = 0; bltcpt += 2; }
					if (x0 < 0) { x0 = 15; bltcpt -= 2; }
				}

				bltcpt += dmy;
				writeBit = true;
			}

			if ((bltcon0 & (uint)BLTCON0.USEA) != 0)
			{
				if (sign)
					bltapt += bltbmod;
				else
					bltapt += bltamod;
			}

			sign = (short)bltapt < 0;

			//first write goes to bltdpt, thereafter bltdpt = bltcpt
			bltdpt = bltcpt;

			length--;
			if (length != 0)
				status = BlitterState.LineA;
			else
				status = BlitterState.LineEnd;

			return true;
		}

		private bool LineEnd()
		{
			//put back the current shifts/sign bit
			bltcon0 = (bltcon0 & 0x0fff) | (uint)(x0 << 12);
			bltcon1 = (bltcon1 & 0x0fff) | (uint)(ror << 12);
			bltcon1 &= (uint)~BLTCON1.SIGN;
			if (sign) bltcon1 |= (uint)BLTCON1.SIGN;

			//clear BZERO if necessary and disable BBUSY in DMACON
			ushort dmacon = 1 << 14;
			if (bltzero != 0)
				dmacon |= 1 << 13;

			dma.WriteDMACON(dmacon);

			//write blitter interrupt bit to INTREQ, trigger blitter done
			interrupt.AssertInterrupt(Types.Interrupt.BLIT);

			status = BlitterState.Idle;
			return false;
		}

		private void LineImmediate(uint insaddr)
		{
			bool useA = (bltcon0 & (uint)BLTCON0.USEA) != 0;
			bool useB = (bltcon0 & (uint)BLTCON0.USEB) != 0;
			bool useC = (bltcon0 & (uint)BLTCON0.USEC) != 0;
			bool sing = (bltcon1 & (uint)BLTCON1.SING) != 0;
			bool sign = (bltcon1 & (uint)BLTCON1.SIGN) != 0;
			bool doff = (bltcon1 & (uint)BLTCON1.DOFF) != 0;
			int x0 = (int)(bltcon0 >> 12);
			int ror = (int)(bltcon1 >> 12);
			int length = (int)(bltsize >> 6);
			if (length == 0)
			{
				interrupt.AssertInterrupt(Types.Interrupt.BLIT);
				return;
			}

			uint dmx = ((bltcon1 & (uint)BLTCON1.SUL) != 0) ? (uint)-bltcmod : bltcmod;
			uint dmy = ((bltcon1 & (uint)BLTCON1.AUL) != 0) ? (uint)-bltcmod : bltcmod;

			int sx = ((bltcon1 & (uint)BLTCON1.AUL) != 0) ? -1 : 1;
			int sy = ((bltcon1 & (uint)BLTCON1.SUL) != 0) ? -1 : 1;

			uint bltzero = 0;

			//set BBUSY and BZERO
			dma.WriteDMACON(0x8000 + (1 << 14) + (1 << 13));

			bool writeBit = true;

			while (length-- > 0)
			{
				if (useB)
					bltbdat = chipRam.ImmediateRead(insaddr, bltbpt, Size.Word);

				if (useC)
					bltcdat = chipRam.ImmediateRead(insaddr, bltcpt, Size.Word);

				uint bltadatsh = (ushort)((bltadat & bltafwm) >> x0);
				uint bltbdatror = (ushort)(((bltbdat << 16) | bltbdat) >> ror);
				if (ror-- == 0) ror = 15;

				bltbdatror = (bltbdatror&1)!=0?0xffffu:0;

				bltddat = 0;
				if ((bltcon0 & 0x01) != 0) bltddat |= ~bltadatsh & ~bltbdatror & ~bltcdat & 0xffff;
				if ((bltcon0 & 0x02) != 0) bltddat |= ~bltadatsh & ~bltbdatror & bltcdat;
				if ((bltcon0 & 0x04) != 0) bltddat |= ~bltadatsh & bltbdatror & ~bltcdat;
				if ((bltcon0 & 0x08) != 0) bltddat |= ~bltadatsh & bltbdatror & bltcdat;
				if ((bltcon0 & 0x10) != 0) bltddat |= bltadatsh & ~bltbdatror & ~bltcdat;
				if ((bltcon0 & 0x20) != 0) bltddat |= bltadatsh & ~bltbdatror & bltcdat;
				if ((bltcon0 & 0x40) != 0) bltddat |= bltadatsh & bltbdatror & ~bltcdat;
				if ((bltcon0 & 0x80) != 0) bltddat |= bltadatsh & bltbdatror & bltcdat;

				if (useB)
				{
					bltbdat = chipRam.ImmediateRead(insaddr, bltbpt, Size.Word);
					bltbpt += bltbmod;
				}

				//oddly, USEC must be checked, not USED
				if (useC)
				{
					if (writeBit)
					{
						if (!doff)
							chipRam.ImmediateWrite(insaddr, bltdpt, bltddat, Size.Word);
						if (sing) writeBit = false;
					}
				}

				bltzero |= bltddat;

				if ((bltcon1 & (uint)BLTCON1.SUD) != 0)
				{
					if (!sign)
					{
						bltcpt += dmx;
						writeBit = true;
					}

					x0 += sx;
					if (x0 >= 16) { x0 = 0; bltcpt += 2; }
					if (x0 < 0) { x0 = 15; bltcpt -= 2; }
				}
				else
				{
					if (!sign)
					{
						x0 += sy;
						if (x0 >= 16) { x0 = 0; bltcpt += 2; }
						if (x0 < 0) { x0 = 15; bltcpt -= 2; }
					}

					bltcpt += dmy;
					writeBit = true;
				}

				if (useA)
				{
					if (sign)
						bltapt += bltbmod;
					else
						bltapt += bltamod;
				}

				sign = (short)bltapt < 0;

				//first write goes to bltdpt, thereafter bltdpt = bltcpt
				bltdpt = bltcpt;
			}

			//put back the current shifts/sign bit
			bltcon0 = (bltcon0 & 0x0fff) | (uint)(x0 << 12);
			bltcon1 = (bltcon1 & 0x0fff) | (uint)(ror << 12);
			bltcon1 &= (uint)~BLTCON1.SIGN;
			if (sign) bltcon1 |= (uint)BLTCON1.SIGN;

			//clear BZERO if necessary and disable BBUSY in DMACON
			ushort dmacon = 0;//1 << 14;
			if (bltzero != 0)
				dmacon |= 1 << 13;

			dma.WriteDMACON(dmacon);

			//write blitter interrupt bit to INTREQ, trigger blitter done
			//interrupt.AssertInterrupt(Types.Interrupt.BLIT);
			//status = BlitterState.Idle;

			interruptDelayCountdown = 20;
			status = BlitterState.ImmediateBlitInterruptDelay;
		}

		private void BlitImmediate(uint insaddr, uint width, uint height)
		{
			uint mode = (bltcon1 >> 3) & 3;
			int ashift = (int)(bltcon0 >> 12);
			int bshift = (int)(bltcon1 >> 12);

			uint bltzero = 0;
			uint s_bltadat, s_bltbdat;

			//set BBUSY and BZERO
			dma.WriteDMACON(0x8000 + (1 << 14) + (1 << 13));

			uint bltabits = 0;
			uint bltbbits = 0;
			uint fci = bltcon1 & (1u << 2);
			ClearDelayedWrite();

			for (uint h = 0; h < height; h++)
			{
				for (uint w = 0; w < width; w++)
				{
					if ((bltcon0 & (1u << 11)) != 0)
						bltadat = chipRam.ImmediateRead(insaddr, bltapt, Size.Word);

					s_bltadat = bltadat;

					if (w == 0) s_bltadat &= bltafwm;
					if (w == width - 1) s_bltadat &= bltalwm;

					if ((bltcon1 & (1u << 1)) != 0)
					{
						s_bltadat <<= ashift;                 // 0000000000000111:1111111111111000, say ash = 3
						s_bltadat |= bltabits;                // 0000000000000111:1111111111111aaa
						bltabits = s_bltadat >> 16;           // 0000000000000000:0000000000000111
						s_bltadat &= 0xffff;                  // 0000000000000000:1111111111111aaa
					}
					else
					{
						s_bltadat <<= (16 - ashift);          // 0001111111111111:1110000000000000
						s_bltadat |= bltabits;                // aaa1111111111111:1110000000000000
						bltabits = s_bltadat << 16;           // 1110000000000000:0000000000000000
						s_bltadat >>= 16;                     // 0000000000000000:aaa1111111111111
					}

					if ((bltcon0 & (1u << 10)) != 0) 
						bltbdat = chipRam.ImmediateRead(insaddr, bltbpt, Size.Word);

					s_bltbdat = bltbdat;

					if ((bltcon1 & (1u << 1)) != 0)
					{
						s_bltbdat <<= bshift;
						s_bltbdat |= bltbbits;
						bltbbits = s_bltbdat >> 16;
						s_bltbdat &= 0xffff;
					}
					else
					{
						s_bltbdat <<= (16 - bshift);
						s_bltbdat |= bltbbits;
						bltbbits = s_bltbdat << 16;
						s_bltbdat >>= 16;
					}

					if ((bltcon0 & (1u << 9)) != 0)
						bltcdat = chipRam.ImmediateRead(insaddr, bltcpt, Size.Word);

					bltddat = 0;
					if ((bltcon0 & 0x01) != 0) bltddat |= ~s_bltadat & ~s_bltbdat & ~bltcdat & 0xffff;
					if ((bltcon0 & 0x02) != 0) bltddat |= ~s_bltadat & ~s_bltbdat & bltcdat;
					if ((bltcon0 & 0x04) != 0) bltddat |= ~s_bltadat & s_bltbdat & ~bltcdat;
					if ((bltcon0 & 0x08) != 0) bltddat |= ~s_bltadat & s_bltbdat & bltcdat;
					if ((bltcon0 & 0x10) != 0) bltddat |= s_bltadat & ~s_bltbdat & ~bltcdat;
					if ((bltcon0 & 0x20) != 0) bltddat |= s_bltadat & ~s_bltbdat & bltcdat;
					if ((bltcon0 & 0x40) != 0) bltddat |= s_bltadat & s_bltbdat & ~bltcdat;
					if ((bltcon0 & 0x80) != 0) bltddat |= s_bltadat & s_bltbdat & bltcdat;

					Fill();

					bltzero |= bltddat;

					if (((bltcon0 & (1u << 8)) != 0) && ((bltcon1 & (1u << 7)) == 0))
						DelayedWriteImmediate(insaddr, bltdpt, (ushort)bltddat);

					if ((bltcon1 & (1u << 1)) != 0)
					{
						if ((bltcon0 & (1u << 11)) != 0) bltapt -= 2;
						if ((bltcon0 & (1u << 10)) != 0) bltbpt -= 2;
						if ((bltcon0 & (1u << 9)) != 0) bltcpt -= 2;
						if ((bltcon0 & (1u << 8)) != 0) bltdpt -= 2;
					}
					else
					{
						if ((bltcon0 & (1u << 11)) != 0) bltapt += 2;
						if ((bltcon0 & (1u << 10)) != 0) bltbpt += 2;
						if ((bltcon0 & (1u << 9)) != 0) bltcpt += 2;
						if ((bltcon0 & (1u << 8)) != 0) bltdpt += 2;
					}
				}
				if ((bltcon1 & (1u << 1)) != 0)
				{
					if ((bltcon0 & (1u << 11)) != 0) bltapt -= bltamod;
					if ((bltcon0 & (1u << 10)) != 0) bltbpt -= bltbmod;
					if ((bltcon0 & (1u << 9)) != 0) bltcpt -= bltcmod;
					if ((bltcon0 & (1u << 8)) != 0) bltdpt -= bltdmod;
				}
				else
				{
					if ((bltcon0 & (1u << 11)) != 0) bltapt += bltamod;
					if ((bltcon0 & (1u << 10)) != 0) bltbpt += bltbmod;
					if ((bltcon0 & (1u << 9)) != 0) bltcpt += bltcmod;
					if ((bltcon0 & (1u << 8)) != 0) bltdpt += bltdmod;
				}

				//reset carry
				bltcon1 &= ~(1u << 2);
				bltcon1 |= fci;
			}
			DelayedWriteImmediate(insaddr);

			//clear BZERO if necessary and disable BBUSY in DMACON
			ushort dmacon = 0;//1 << 14;
			if (bltzero != 0)
				dmacon |= 1 << 13;

			dma.WriteDMACON(dmacon);

			//write blitter interrupt bit to INTREQ, trigger blitter done
			//interrupt.AssertInterrupt(Types.Interrupt.BLIT);
			//status = BlitterState.Idle;

			interruptDelayCountdown = 20;
			status = BlitterState.ImmediateBlitInterruptDelay;
		}

		private int interruptDelayCountdown;
		private bool BlitterInterruptDelay()
		{
			interruptDelayCountdown--;
			if (interruptDelayCountdown > 0) return false;
			interruptDelayCountdown = 0;

			dma.WriteDMACON(1<<14);

			interrupt.AssertInterrupt(Types.Interrupt.BLIT);
			status = BlitterState.Idle;
			return false;
		}

		public uint DebugChipsetRead(uint address, Size size)
		{
			uint value = 0;
			switch (address)
			{
				case ChipRegs.BLTCON0: value = bltcon0; break;
				case ChipRegs.BLTCON1: value = bltcon1; break;

				case ChipRegs.BLTAFWM: value = bltafwm; break;
				case ChipRegs.BLTALWM: value = bltalwm; break;

				case ChipRegs.BLTCPTH: value = bltcpt >> 16; break;
				case ChipRegs.BLTCPTL: value = bltcpt & 0xffff; break;
				case ChipRegs.BLTBPTH: value = bltbpt >> 16; break;
				case ChipRegs.BLTBPTL: value = bltbpt & 0xffff; break;
				case ChipRegs.BLTAPTH: value = bltapt >> 16; break;
				case ChipRegs.BLTAPTL: value = bltapt & 0xffff; break;
				case ChipRegs.BLTDPTH: value = bltdpt >> 16; break;
				case ChipRegs.BLTDPTL: value = bltdpt & 0xffff; break;

				case ChipRegs.BLTSIZE: value = bltsize; break;

				case ChipRegs.BLTCON0L: value = bltcon0; break;

				case ChipRegs.BLTSIZV: value = bltsizv; break;

				case ChipRegs.BLTSIZH: value = bltsizh; break;

				case ChipRegs.BLTCMOD: value = bltcmod; break;
				case ChipRegs.BLTBMOD: value = bltbmod; break;
				case ChipRegs.BLTAMOD: value = bltamod; break;
				case ChipRegs.BLTDMOD: value = bltdmod; break;

				case ChipRegs.BLTCDAT: value = bltcdat; break;
				case ChipRegs.BLTBDAT: value = bltbdat; break;
				case ChipRegs.BLTADAT: value = bltadat; break;
				case ChipRegs.BLTDDAT: value = bltddat; break;
			}
			return value;
		}

		private int counter = 0;
		private string filename;

		private void WriteBlitterState()
		{
			var b = new List<string>
			{
				"{",
				$"bltcon0 : {bltcon0},",
				$"bltcon1 : {bltcon1},",
				$"bltapt : {bltapt},",
				$"bltbpt : {bltbpt},",
				$"bltcpt : {bltcpt},",
				$"bltdpt : {bltdpt},",
				$"bltamod : {bltamod},",
				$"bltbmod : {bltbmod},",
				$"bltcmod : {bltcmod},",
				$"bltdmod : {bltdmod},",
				$"bltadat : {bltadat},",
				$"bltbdat : {bltbdat},",
				$"bltcdat : {bltcdat},",
				$"bltddat : {bltddat},",
				$"bltafwm : {bltafwm},",
				$"bltalwm : {bltalwm},",
				$"bltsize : {bltsize},",
				$"bltsizh : {bltsizh},",
				$"bltsizv : {bltsizv},",
				"},"
			};

			if (counter == 0)
				filename = Path.Combine("blits/", $"blitter-{DateTime.Now:yyyy-MM-dd-HHmmss-fff}.txt");

			if (counter < 1000)
				File.AppendAllLines(filename, b);

			counter++;
		}

		private void DumpBlitterState(uint insaddr, uint width, uint height)
		{
			logger.LogTrace($"BLIT! @{insaddr:X6} {width}x{height} = {width * 16}bits x {height} = {width * 16 * height} bits = {width * height * 2} bytes");

			logger.LogTrace($"A->{bltapt:X6} %{(int)bltamod,9} >> {bltcon0 >> 12,2} {(((bltcon0 >> 11) & 1) != 0 ? "on " : "off")} A {bltadat:X4}");
			logger.LogTrace($"B->{bltbpt:X6} %{(int)bltbmod,9} >> {bltcon1 >> 12,2} {(((bltcon0 >> 10) & 1) != 0 ? "on " : "off")} B {bltbdat:X4}");
			logger.LogTrace($"C->{bltcpt:X6} %{(int)bltcmod,9} >> -- {(((bltcon0 >> 9) & 1) != 0 ? "on " : "off")} C {bltcdat:X4}");
			logger.LogTrace($"D->{bltdpt:X6} %{(int)bltdmod,9} >> -- {(((bltcon0 >> 8) & 1) != 0 ? "on " : "off")} D {bltddat:X4}");
			logger.LogTrace($"M {bltafwm.ToBin(16)} {bltalwm.ToBin(16)}");
			logger.LogTrace($"cookie: {bltcon0 & 0xff:X2} {((bltcon1 & 2) != 0 ? "descending" : "ascending")}");
			//logger.LogTrace("ABC");
			//if ((bltcon0 & 0x01) != 0) logger.LogTrace("000");
			//if ((bltcon0 & 0x02) != 0) logger.LogTrace("001");
			//if ((bltcon0 & 0x04) != 0) logger.LogTrace("010");
			//if ((bltcon0 & 0x08) != 0) logger.LogTrace("011");
			//if ((bltcon0 & 0x10) != 0) logger.LogTrace("100");
			//if ((bltcon0 & 0x20) != 0) logger.LogTrace("101");
			//if ((bltcon0 & 0x40) != 0) logger.LogTrace("110");
			//if ((bltcon0 & 0x80) != 0) logger.LogTrace("111");
			if ((bltcon1 & (3 << 3)) != 0 && (bltcon1 & (1u << 1)) != 0)
				logger.LogTrace($"Fill EFE:{(bltcon1 >> 4) & 1} IFE:{(bltcon1 >> 3) & 1} FCI:{(bltcon1 >> 2) & 1}");
		}

		private void DumpBlitterState(uint insaddr, uint length)
		{
			logger.LogTrace($"LINE! @{insaddr:X6} Len:{length}");

			logger.LogTrace($"A->{bltapt:X6} %{(int)bltamod,9} >> {bltcon0 >> 12,2} {(((bltcon0 >> 11) & 1) != 0 ? "on " : "off")} A {bltadat:X4}");
			logger.LogTrace($"B->{bltbpt:X6} %{(int)bltbmod,9} >> {bltcon1 >> 12,2} {(((bltcon0 >> 10) & 1) != 0 ? "on " : "off")} B {bltbdat:X4}");
			logger.LogTrace($"C->{bltcpt:X6} %{(int)bltcmod,9} >> -- {(((bltcon0 >> 9) & 1) != 0 ? "on " : "off")} C {bltcdat:X4}");
			logger.LogTrace($"D->{bltdpt:X6} %{(int)bltdmod,9} >> -- {(((bltcon0 >> 8) & 1) != 0 ? "on " : "off")} D {bltddat:X4}");
			logger.LogTrace($"M {bltafwm.ToBin(16)} {bltalwm.ToBin(16)}");
			logger.LogTrace($"X {bltcon0.ToBin(16)} {bltcon1.ToBin(16)}");
			logger.LogTrace($"SIGN {((bltcon1 & 64) != 0 ? "1" : "0")}");
			logger.LogTrace($"OVF  {((bltcon1 & 32) != 0 ? "1" : "0")}");
			logger.LogTrace($"SUD  {((bltcon1 & 16) != 0 ? "1" : "0")}");
			logger.LogTrace($"SUL  {((bltcon1 & 8) != 0 ? "1" : "0")}");
			logger.LogTrace($"AUL  {((bltcon1 & 4) != 0 ? "1" : "0")}");
			logger.LogTrace($"SING {((bltcon1 & 2) != 0 ? "1" : "0")}");
			logger.LogTrace($"cookie: {bltcon0 & 0xff:X2}");
			//logger.LogTrace("ABC");
			//if ((bltcon0 & 0x01) != 0) logger.LogTrace("000");
			//if ((bltcon0 & 0x02) != 0) logger.LogTrace("001");
			//if ((bltcon0 & 0x04) != 0) logger.LogTrace("010");
			//if ((bltcon0 & 0x08) != 0) logger.LogTrace("011");
			//if ((bltcon0 & 0x10) != 0) logger.LogTrace("100");
			//if ((bltcon0 & 0x20) != 0) logger.LogTrace("101");
			//if ((bltcon0 & 0x40) != 0) logger.LogTrace("110");
			//if ((bltcon0 & 0x80) != 0) logger.LogTrace("111");
			//if ((bltcon1 & (3 << 3)) != 0 && (bltcon1 & (1u << 1)) != 0)
			//	logger.LogTrace($"Fill EFE:{(bltcon1 >> 4) & 1} IFE:{(bltcon1 >> 3) & 1} FCI:{(bltcon1 >> 2) & 1}");
		}

		public void Save(JArray obj)
		{
			var jo = PersistenceManager.ToJObject(this, "blitter");
			jo.Add("writecacheAddress", writecache.Address);
			jo.Add("writecacheValue", writecache.Value);
			obj.Add(jo);
		}

		public void Load(JObject obj)
		{
			if (!PersistenceManager.Is(obj, "blitter")) return;

			PersistenceManager.FromJObject(this, obj);
			writecache.Address = uint.Parse((string)obj.GetValue("writecacheAddress"));
			writecache.Value = ushort.Parse((string)obj.GetValue("writecacheValue"));
		}
	}
	
	/*
	https://eab.abime.net/showthread.php?t=104887

	/-1-\   /-2-\
	A - B - X - Y - OUT

	A: Always A channel. Idle cycle if !BLTCON0(A)
	B: Always B channel. Skipped if !BLTCON0(B) (Shortcut connection 1 active).
	X: Can be C or D or fill mode idle cycle.
	Y: D or skipped.

	Normal mode:

	If BLTCON0(C) AND !BLTCON0(D): X=C, shortcut connection 2 is active.
	If !BLTCON0(C) AND BLTCON0(D): X=D, shortcut connection 2 is active.
	If !BLTCON0(C) AND !BLTCON0(D): X=idle cycle, shortcut connection 2 is active.
	If BLTCON0(C) AND BLTCON0(D): X=C, Y=D

	Fill mode extra special case:

	If BLTCON0(D) and !BLTCON0(C): Add extra idle cycle. X=idle cycle,Y=D

	USE    A  B  X  Y   cyc
	none   .  _  .  _    2
	D      .  _  D  _    2
	C      .  _  C  _    2
	CD     .  _  C  D    3
	B      .  B  .  _    3
	BD     .  B  D  _    3
	BC     .  B  C  _    3
	BCD    .  B  C  D    4
	A      A  _  .  _    2
	AD     A  _  D  _    2
	AC     A  _  C  _    2
	ACD    A  _  C  D    3
	AB     A  B  .  _    3
	ABD    A  B  D  _    3
	ABC    A  B  C  _    3
	ABCD   A  B  C  D    4

	fill, D without C (X becomes an idle, D moves to Y):
	D      .  _  .  D    3
	BD     .  B  .  D    4
	AD     A  _  .  D    3
	ABD    A  B  .  D    4
	*/

}
