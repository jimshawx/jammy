using Jammy.Core.Interface.Interfaces;
using Jammy.Core.Persistence;
using Jammy.Core.Types;
using Jammy.Core.Types.Types;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Newtonsoft.Json.Linq;
using System;

/*
	Copyright 2020-2026 James Shaw. All Rights Reserved.
*/

namespace Jammy.Core.Custom.Audio
{
	public class Audio : IAudio
	{
		protected readonly IChipsetClock clock;
		protected readonly IChipRAM memory;
		protected readonly IInterrupt interrupt;
		private readonly IDMA dma;
		protected readonly EmulationSettings settings;
		protected readonly ILogger logger;
		protected readonly uint[] intr = { Types.Interrupt.AUD0, Types.Interrupt.AUD1, Types.Interrupt.AUD2, Types.Interrupt.AUD3 };
		protected readonly DMA[] chanbit = { DMA.AUD0EN, DMA.AUD1EN, DMA.AUD2EN, DMA.AUD3EN };
		protected readonly AudioChannel[] ch = new AudioChannel[4] { new AudioChannel(), new AudioChannel(), new AudioChannel(), new AudioChannel()};

		private const double LOW_PASS_FILTER_FREQUENCY = 3275.0;   // LED filter A500/A1200
		private const double A500_FIXED_FILTER_FREQUENCY = 4900.0; // Hardware filter A500
		private const double A1200_FIXED_FILTER_FREQUENCY = 28867.0; // Hardware filter A1200

		protected const int SAMPLE_RATE = 31200;
		protected const int SAMPLE_SIZE = 2;//1 for 8bit, 2 for 16bit
		protected const int BUFFER_SIZE = 3120 * SAMPLE_SIZE;

		public Audio(IChipsetClock clock, IChipRAM memory, IInterrupt interrupt, IDMA dma, IOptions<EmulationSettings> settings, ILogger<Audio> logger)
		{
			this.clock = clock;
			this.memory = memory;
			this.interrupt = interrupt;
			this.dma = dma;
			this.settings = settings.Value;
			this.logger = logger;

			InitMixer();
			InitLowPassFilter();
		}

		//audio frequency is CPUHz (7.14MHz) / 200, 35.7KHz

		//HRM p141
		//NTSC 2 samples/ line * 262.5 lines/frame * 59.94 frames/ second= 31,469 samples/ sec
		//PAL  2 samples/ line * 312 lines/frame * 50 frames/ second= 31,200 samples/ sec
		//hardware says it's designed to do a max of 28867

		//Thinking out loud:
		//The audio hardware can DMA 1 word per channel (2 8bit samples) per scanline
		//On PAL  there are 312 scanlines @ 50Hz, so the rate is 2*50*312Hz = 31.200KHz max
		//On NTSC there are 262 scanlines @ 60Hz, so the rate is 2*60*262Hz = 31.440KHz max

		public void Emulate()
		{
			for (int i = 0; i < 4; i++)
				RunAudioStateMachine(i);

			const int DMA_START = 1;
			switch (clock.HorizontalPos)
			{
				case DMA_START + 0x0C: DoAudioDMA(0, ChipRegs.AUD0DAT, DMA.AUD0EN); break;
				case DMA_START + 0x0E: DoAudioDMA(1, ChipRegs.AUD1DAT, DMA.AUD1EN); break;
				case DMA_START + 0x10: DoAudioDMA(2, ChipRegs.AUD2DAT, DMA.AUD2EN); break;
				case DMA_START + 0x12: DoAudioDMA(3, ChipRegs.AUD3DAT, DMA.AUD3EN); break;
			}

			//sample audper for hardware mix
			//for PAL this would be 2 samples per line, 312 lines, 50 Hz = 31200Hz
			if (clock.HorizontalPos == 0 || clock.HorizontalPos == 113)
				AudioMix(ch);
		}

		public void Reset()
		{
			for (int i = 0; i < 4; i++)
				ch[i].Clear();

			adkcon = 0;
			dmacon = 0;
			intreq = 0;
			intena = 0;

			//debugging
			lastMod = 0;
		}

		private void DoAudioDMA(int channel, uint reg, DMA dmabit)
		{
			if (ch[channel].dma_pending && IsDMAEnabled(channel))
			{	
				dma.ReadReg(DMASource.Agnus, ch[channel].working_audlc, dmabit, Size.Word, reg);
				ch[channel].working_audlc += 2;
				ch[channel].working_audlen--;
				if (ch[channel].working_audlen == 0)
				{
					ch[channel].working_audlen = ch[channel].audlen;
					ch[channel].working_audlc = ch[channel].audlc;
				}
			}
			ch[channel].dma_pending = false;
		}

		private void RunAudioStateMachine(int channel)
		{
			switch (ch[channel].state)
			{
				case AudioState._000:
					ch[channel].working_audper = ch[channel].audper;
					break;

				case AudioState._001:
					if (!IsDMAEnabled(channel))
					{
						ch[channel].state = AudioState._000;
						break;
					}
					ch[channel].dma_pending = true;
					break;

				case AudioState._101:
					if (!IsDMAEnabled(channel))
					{
						ch[channel].state = AudioState._000;
						break;
					}
					ch[channel].dma_pending = true;
					break;

				case AudioState._010:
				case AudioState._011:
					PlayLoop(channel);
					break;

				case AudioState._100: 
				case AudioState._110:
				case AudioState._111:
					ch[channel].state = AudioState._000;
					break;
			}
		}

		private void PlayLoop(int channel)
		{
			if (ch[channel].working_audper != 1)
			{
				ch[channel].working_audper--;
				return;
			}

			ch[channel].working_audper = ch[channel].audper;

			ushort modulation = (ushort)((adkcon >> channel) & 0x11);

			//if there's no modulation
			if (modulation == 0)
			{
				ch[channel].working_auddat = ushort.RotateRight(ch[channel].working_auddat, 8);
			}
			//modulation enabled
			else
			{
				if (channel != 3)
				{
					if ((modulation & 0x10) != 0 && ch[channel].state == AudioState._011)
						ch[channel + 1].working_audper = ch[channel + 1].audper = ch[channel].working_auddat;

					if ((modulation & 0x01) != 0 && ch[channel].state == AudioState._010)
						ch[channel + 1].audvol = MapAudvol(ch[channel].working_auddat);
				}
			}

			//in IRQ mode, an interrupt is sent for each word in state _011
			//unless the interrupt remains unserviced, in which case it goes idle
			if (!IsDMAEnabled(channel) && ch[channel].state == AudioState._011)
			{
				if (IsIRQPending(channel))
					ch[channel].state = AudioState._000;
				else
					interrupt.AssertInterrupt(intr[channel]);
			}

			//in DMA mode, implement the rules for when to do DMA
			if (IsDMAEnabled(channel))
			{
				//modulating volume, or no modulation, do a DMA when going from state _011 to _010
				if ((modulation == 0x01 || modulation == 0x00) && ch[channel].state == AudioState._011)
					ch[channel].dma_pending = true;

				//modulating period, do a DMA when going from state _010 to _011
				else if (modulation == 0x10 && ch[channel].state == AudioState._010)
					ch[channel].dma_pending = true;

				//modulating both, do a DMA in both directions
				else if (modulation == 0x11)
					ch[channel].dma_pending = true;

				//update from live auddat
				if (ch[channel].dma_pending)
					ch[channel].working_auddat = ch[channel].auddat;
			}

			//flip to the other state
			if (ch[channel].state == AudioState._010) ch[channel].state = AudioState._011;
			else if (ch[channel].state == AudioState._011) ch[channel].state = AudioState._010;
		}

		private bool IsDMAEnabled(int channel)
		{
			return ((DMA)dmacon & (DMA.DMAEN | chanbit[channel])) == (DMA.DMAEN | chanbit[channel]);
		}

		private bool IsIRQPending(int channel)
		{
			return (intreq & (1 << (int)intr[channel])) != 0;
		}

		private ushort dmacon = 0;
		private ushort intreq = 0;
		private ushort intena = 0;
		private ushort adkcon = 0;

		public void WriteDMACON(ushort v)
		{
			dmacon = v;

			for (int channel = 0; channel < 4; channel++)
				if (ch[channel].state == AudioState._000 && IsDMAEnabled(channel))
				{
					ch[channel].working_audlen = ch[channel].audlen;
					ch[channel].working_audper = ch[channel].audper;
					ch[channel].working_audlc = ch[channel].audlc;
					ch[channel].dma_pending = true;
					ch[channel].state = AudioState._001;
				}
		}

		public void WriteINTREQ(ushort v)
		{
			intreq = v;
		}

		public void WriteINTENA(ushort v)
		{
			intena = v;
		}

		//debugging
		private ushort lastMod = 0;

		private void WriteADKCON(ushort v)
		{
			if ((v & 0x8000) != 0)
				adkcon |= (ushort)v;
			else
				adkcon &= (ushort)~v;

			v = (ushort)(adkcon & 0xff);

			/* debugging */
			if (v != lastMod)
			{
				if ((v & 1) != 0) logger.LogTrace("C0 modulates volume");
				if ((v & 2) != 0) logger.LogTrace("C1 modulates volume");
				if ((v & 4) != 0) logger.LogTrace("C2 modulates volume");
				if ((v & 8) != 0) logger.LogTrace("C3 modulates volume");
				v >>= 4;
				if ((v & 1) != 0) logger.LogTrace("C0 modulates frequency");
				if ((v & 2) != 0) logger.LogTrace("C1 modulates frequency");
				if ((v & 4) != 0) logger.LogTrace("C2 modulates frequency");
				if ((v & 8) != 0) logger.LogTrace("C3 modulates frequency");

				if (v == 0) logger.LogTrace("No modulation");
				lastMod = v;
			}
			/* debugging */
		}

		private void AUDxDATWritten(int channel)
		{
			switch (ch[channel].state)
			{
				case AudioState._000:
					if (!IsDMAEnabled(channel) && !IsIRQPending(channel))
					{
						interrupt.AssertInterrupt(intr[channel]);
						ch[channel].state = AudioState._010;
					}
					break;

				case AudioState._001:
					if (!IsDMAEnabled(channel))
					{ 
						ch[channel].state = AudioState._000;
					}
					else
					{
						if (ch[channel].working_audlen != 0)
							ch[channel].working_audlen--;

						interrupt.AssertInterrupt(intr[channel]);

						ch[channel].state = AudioState._101;
					}
					break;

				case AudioState._101:
					if (!IsDMAEnabled(channel))
					{
						ch[channel].state = AudioState._000;
					}
					else
					{
						ch[channel].working_audper = ch[channel].audper;
						ch[channel].working_auddat = ch[channel].auddat;

						ch[channel].state = AudioState._010;
					}
					break;

				case AudioState._010:
				case AudioState._011:
					break;
			}
		}

		public void Write(uint insaddr, uint address, ushort value)
		{
			switch (address)
			{
				case ChipRegs.AUD0PER: ch[0].audper = value; break;
				case ChipRegs.AUD0VOL: ch[0].audvol = MapAudvol(value); break;
				case ChipRegs.AUD0LEN: ch[0].audlen = value; break;
				case ChipRegs.AUD0DAT: ch[0].auddat = value; AUDxDATWritten(0); break;
				case ChipRegs.AUD0LCH: ch[0].audlc = (ch[0].audlc & 0x0000ffff) | ((uint)value << 16); break;
				case ChipRegs.AUD0LCL: ch[0].audlc = ((ch[0].audlc & 0xffff0000) | (uint)(value & 0xfffe)); break;

				case ChipRegs.AUD1PER: ch[1].audper = value; break;
				case ChipRegs.AUD1VOL: ch[1].audvol = MapAudvol(value); break;
				case ChipRegs.AUD1LEN: ch[1].audlen = value; break;
				case ChipRegs.AUD1DAT: ch[1].auddat = value; AUDxDATWritten(1); break;
				case ChipRegs.AUD1LCH: ch[1].audlc = (ch[1].audlc & 0x0000ffff) | ((uint)value << 16); break;
				case ChipRegs.AUD1LCL: ch[1].audlc = ((ch[1].audlc & 0xffff0000) | (uint)(value & 0xfffe)); break;

				case ChipRegs.AUD2PER: ch[2].audper = value; break;
				case ChipRegs.AUD2VOL: ch[2].audvol = MapAudvol(value); break;
				case ChipRegs.AUD2LEN: ch[2].audlen = value; break;
				case ChipRegs.AUD2DAT: ch[2].auddat = value; AUDxDATWritten(2); break;
				case ChipRegs.AUD2LCH: ch[2].audlc = (ch[2].audlc & 0x0000ffff) | ((uint)value << 16); break;
				case ChipRegs.AUD2LCL: ch[2].audlc = ((ch[2].audlc & 0xffff0000) | (uint)(value & 0xfffe)); break;

				case ChipRegs.AUD3PER: ch[3].audper = value; break;
				case ChipRegs.AUD3VOL: ch[3].audvol = MapAudvol(value); break;
				case ChipRegs.AUD3LEN: ch[3].audlen = value; break;
				case ChipRegs.AUD3DAT: ch[3].auddat = value; AUDxDATWritten(3); break;
				case ChipRegs.AUD3LCH: ch[3].audlc = (ch[3].audlc & 0x0000ffff) | ((uint)value << 16); break;
				case ChipRegs.AUD3LCL: ch[3].audlc = ((ch[3].audlc & 0xffff0000) | (uint)(value & 0xfffe)); break;

				case ChipRegs.ADKCON: WriteADKCON(value); break;
			}
			//DumpDiff();
		}

		public ushort Read(uint insaddr, uint address)
		{
			ushort value = 0;
			switch (address)
			{
				case ChipRegs.ADKCONR: value = (ushort)(adkcon & 0x00ff); break;
			}
			return value;
		}

		public uint DebugChipsetRead(uint address, Size size)
		{
			ushort value = 0;
			switch (address)
			{
				case ChipRegs.AUD0PER: value = ch[0].audper; break;
				case ChipRegs.AUD0VOL: value = ch[0].audvol; break;
				case ChipRegs.AUD0LEN: value = ch[0].audlen; break;
				case ChipRegs.AUD0DAT: value = ch[0].auddat; break;
				case ChipRegs.AUD0LCH: value = (ushort)(ch[0].audlc >> 16); break;
				case ChipRegs.AUD0LCL: value = (ushort)ch[0].audlc; break;

				case ChipRegs.AUD1PER: value = ch[1].audper; break;
				case ChipRegs.AUD1VOL: value = ch[1].audvol; break;
				case ChipRegs.AUD1LEN: value = ch[1].audlen; break;
				case ChipRegs.AUD1DAT: value = ch[1].auddat; break;
				case ChipRegs.AUD1LCH: value = (ushort)(ch[1].audlc >> 16); break;
				case ChipRegs.AUD1LCL: value = (ushort)ch[1].audlc; break;

				case ChipRegs.AUD2PER: value = ch[2].audper; break;
				case ChipRegs.AUD2VOL: value = ch[2].audvol; break;
				case ChipRegs.AUD2LEN: value = ch[2].audlen; break;
				case ChipRegs.AUD2DAT: value = ch[2].auddat; break;
				case ChipRegs.AUD2LCH: value = (ushort)(ch[2].audlc >> 16); break;
				case ChipRegs.AUD2LCL: value = (ushort)ch[2].audlc; break;

				case ChipRegs.AUD3PER: value = ch[3].audper; break;
				case ChipRegs.AUD3VOL: value = ch[3].audvol; break;
				case ChipRegs.AUD3LEN: value = ch[3].audlen; break;
				case ChipRegs.AUD3DAT: value = ch[3].auddat; break;
				case ChipRegs.AUD3LCH: value = (ushort)(ch[3].audlc >> 16); break;
				case ChipRegs.AUD3LCL: value = (ushort)ch[3].audlc; break;

				case ChipRegs.ADKCONR: value = (ushort)(adkcon & 0x00ff); break;
			}
			return value;
		}

		public enum AudioState
		{
			_000,
			_001,
			_010,
			_011,
			_100,
			_101,
			_110,
			_111,
		}

		public class AudioChannel : IFilter
		{
			//these will get set when the chipregs are reloaded
			public ushort audper { get; set; }
			public ushort audvol { get; set; }
			public ushort audlen { get; set; }
			public ushort auddat { get; set; }
			public uint audlc { get; set; }

			[Persist]
			public ushort working_audper { get; set; }
			[Persist]
			public int working_audlen { get;set; }
			[Persist]
			public ushort working_auddat { get; set; }
			[Persist]
			public uint working_audlc { get; set; }
			[Persist]
			public AudioState state { get; set; }

			[Persist]
			public bool dma_pending { get; set; }

			public byte[] audioBytes { get; set; }
			public int audioBytesIndex { get; set; }
			public FilterChannel filter { get; } = new FilterChannel();

			public void CopyTo(AudioChannel cp)
			{
				cp.audper = this.audper;
				cp.audvol = this.audvol;
				cp.audlen = this.audlen;
				cp.working_auddat = this.working_auddat;
				cp.audlc = this.audlc;
			}

			public void Clear()
			{
				audper = 0;
				audvol = 0;
				audlen = 0;
				working_auddat = 0;
				audlc = 0;
				working_audper = 0;
				working_audlc = 0;
				working_audlen = 0;
				dma_pending = false;
				state = AudioState._000;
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

		private void InitMixer()
		{
			for (int i = 0; i < 4; i++)
			{ 
				ch[i].audioBytes = new byte[BUFFER_SIZE];
				ch[i].audioBytesIndex = 0;
			}
		}

		protected void AudioMix(IFilter[] channels)
		{ 
			//always mix in the audio, whether it's fetching from DMA or audXdat is being battered by the CPU
			for (int i = 0; i< 4; i++)
			{
				if (channels[i].audioBytes.Length <= channels[i].audioBytesIndex) continue;

				ushort volume = (ushort)((ch[i].audvol & (1 << 6)) != 0 ? 64 : (ch[i].audvol & 0x3f));

				//Amiga samples are two 8-bit signed values packed into a word, range -128 to +127
				short s0 = (sbyte)(ch[i].working_auddat >> 8);
				//short s1 = (sbyte)ch[i].auddat;

				if (SAMPLE_SIZE == 1)
				{
#pragma warning disable CS0162 // Unreachable code detected
					//(-128 * 64)>>6 = -128
					//(+127 * 64)>>6 = +127;
					s0 = (short) ((s0* volume) >> 6);
					//s1 = (short) ((s1* volume) >> 6);
					//8-bit PCM is unsigned
					channels[i].audioBytes[channels[i].audioBytesIndex++] = (byte) (s0 + 128);
					//channels[i].audioBytes[channels[i].audioBytesIndex++] = (byte) (s1 + 128);
#pragma warning restore CS0162 // Unreachable code detected
				}
				else
				{
					//(-128 * 64)<<2 = -32768
					//(+127 * 64)<<2 = +32767;
					s0 = (short) ((s0* volume) << 2); s0 |= (short) ((s0 >> 14) & 3);
					//s1 = (short) ((s1* volume) << 2); s1 |= (short) ((s1 >> 14) & 3);

					//16-bit PCM is signed
					channels[i].audioBytes[channels[i].audioBytesIndex++] = (byte) s0;
					channels[i].audioBytes[channels[i].audioBytesIndex++] = (byte) (s0>>8);
					//channels[i].audioBytes[channels[i].audioBytesIndex++] = (byte) s1;
					//channels[i].audioBytes[channels[i].audioBytesIndex++] = (byte) (s1>>8);
				}
			}
		}

		private ushort MapAudvol(ushort audvol)
		{
			//mask with 7f
			//if bit 6 is set, 0x40 else return the value
			audvol &= 0x7f;
			if ((audvol & 0x40) != 0) return 0x40;
			return audvol;
		}

		private AudioChannel[] dc = new AudioChannel[4] { new AudioChannel(), new AudioChannel(), new AudioChannel(), new AudioChannel() };

		private void DumpDiff()
		{
			for (int i = 0; i < 4; i++)
			{
				if (dc[i].audper != ch[i].audper) logger.LogTrace($"AUD{i}PER {dc[i].audper}->{ch[i].audper}");
				if (dc[i].audvol != ch[i].audvol) logger.LogTrace($"AUD{i}VOL {dc[i].audvol}->{ch[i].audvol}");
				if (dc[i].audlen != ch[i].audlen) logger.LogTrace($"AUD{i}LEN {dc[i].audlen}->{ch[i].audlen}");
				if (dc[i].audlc != ch[i].audlc) logger.LogTrace($"AUD{i}LC {dc[i].audlc:X8}->{ch[i].audlc:X8}");
				//if (dc[i].auddat != ch[i].auddat) logger.LogTrace($"AUD{i}DAT {dc[i].auddat}->{ch[i].auddat}");
				ch[i].CopyTo(dc[i]);
			}
		}

		private bool filter = false;
		private bool raw = false;

		private double a1, a2, a3, b1, b2;
		private double a0;

		protected void InitLowPassFilter()
		{
			//low-pass filter A500/A1200
			{
				double sr = SAMPLE_RATE;
				double f = LOW_PASS_FILTER_FREQUENCY;
				double r = Math.Sqrt(2.0);
				double c = 1.0 / Math.Tan(Math.PI * f / sr);

				a1 = 1.0 / (1.0 + r * c + c * c);
				a2 = 2.0 * a1;
				a3 = a1;
				b1 = 2.0 * (1.0 - c * c) * a1;
				b2 = (1.0 - r * c + c * c) * a1;
			}

			//hardware filter A500/1200
			{
				double f = settings.ChipSet == ChipSet.AGA ? A1200_FIXED_FILTER_FREQUENCY : A500_FIXED_FILTER_FREQUENCY;
				double dt = 1.0 / SAMPLE_RATE;
				double rc = 1.0 / (2.0 * Math.PI * f);
				a0 = dt / (rc + dt);
			}
		}

		public class FilterChannel
		{
			//low-pass filter
			public double i1 { get; set; }
			public double i2 { get; set; }
			public double o1 { get; set; }
			public double o2 { get; set; }

			//hardware filter
			public double y1 { get; set; }
		}

		public interface IFilter
		{
			byte[] audioBytes { get; }
			int audioBytesIndex { get; set; }
			FilterChannel filter { get; }
		}

		protected void LowPassFilter(IFilter channel)
		{
			if (raw) return;

			if (SAMPLE_SIZE == 2)
			{
				double o1 = channel.filter.o1;
				double o2 = channel.filter.o2;
				double i1 = channel.filter.i1;
				double i2 = channel.filter.i2;

				for (int s = 0; s < channel.audioBytes.Length; s += 2)
				{
					double i0 = ((short)(channel.audioBytes[s] | (channel.audioBytes[s + 1] << 8))) / 32768.0f;

					//hardware filter
					double output = i0 * a0 + channel.filter.y1 * (1.0 - a0);
					channel.filter.y1 = output;

					//low-pass filter
					if (filter)
					{
						double noutput = a1 * output + a2 * i1 + a3 * i2 - b1 * o1 - b2 * o2;
						o2 = o1;
						o1 = noutput;
						i2 = i1;
						i1 = output;
						output = noutput;
					}

					short v = (short)Math.Clamp(output * 32768.0, -32768.0, 32767.0);
					channel.audioBytes[s] = (byte)v;
					channel.audioBytes[s + 1] = (byte)(v >> 8);
				}

				channel.filter.o1 = o1;
				channel.filter.o2 = o2;
				channel.filter.i1 = i1;
				channel.filter.i2 = i2;
			}
		}

		public void Save(JArray obj)
		{
			var jo = PersistenceManager.ToJObject(this, "audio");

			var chan = new JArray();
			ch[0].Save(chan, "ch0");
			ch[1].Save(chan, "ch1");
			ch[2].Save(chan, "ch2");
			ch[3].Save(chan, "ch3");
			jo.Add("channels", chan);

			obj.Add(jo);
		}

		public void Load(JObject obj)
		{
			if (!PersistenceManager.Is(obj, "audio")) return;

			ch[0].Load((JObject)obj["channels"][0]);
			ch[1].Load((JObject)obj["channels"][1]);
			ch[2].Load((JObject)obj["channels"][2]);
			ch[3].Load((JObject)obj["channels"][3]);

			PersistenceManager.FromJObject(this, obj);
		}

	}
}