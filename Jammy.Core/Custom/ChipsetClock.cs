using Jammy.Core.Interface.Interfaces;
using Jammy.Core.Persistence;
using Jammy.Core.Types;
using Jammy.Core.Types.Types;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;

namespace Jammy.Core.Custom;

/*
	Copyright 2020-2024 James Shaw. All Rights Reserved.
*/

public sealed class ChipsetClock : IChipsetClock
{
	private readonly EmulationSettings settings;
	private readonly ILogger logger;
	
	public uint DisplayScanlines { get; private set; }
	public uint DisplayHorizontal { get { return 227u + LongLine(); } }

	public ChipsetClock(IOptions<EmulationSettings> settings, ILogger<ChipsetClock> logger)
	{
		this.settings = settings.Value;
		this.logger = logger;
		DisplayScanlines = settings.Value.VideoFormat == VideoFormat.NTSC ? 262u : 312u;

		//0->0xe2 (227 clocks) PAL, in NTSC every other line is 228 clocks, starting with a long one
		//0->312 PAL, 0->262 NTSC. Have to watch it because copper only has 8bits of resolution, actually, NTSC, 262, 263, PAL 312, 313
	}

	[Persist]
	public uint HorizontalPos { get; private set; }
	//used for Copper horizontal position comparisons, which are 2 clocks ahead of Agnus
	public uint CopperHorizontalPos { get { return (HorizontalPos + 2) % DisplayHorizontal; } }

	[Persist]
	public uint VerticalPos { get; private set; }

	[Persist]
	public uint FrameCount { get; private set; }

	[Persist]
	public uint Tick { get; private set; }

	private readonly Dictionary<string, uint> lastTick = new Dictionary<string, uint>();
	public uint Delta(string id) { uint dt = Tick - lastTick.GetValueOrDefault(id, 0u); lastTick[id] = Tick; return dt; }

	[Persist]
	public ChipsetClockState ClockState { get; private set; }

	public void Emulate()
	{
		ClockState = 0;

		Tick++;

		if (HorizontalPos == 0)
			ClockState |= ChipsetClockState.StartOfLine;

		if (HorizontalPos == 0 && VerticalPos == 0)
			ClockState |= ChipsetClockState.StartOfFrame;

		//todo: NTSC
		if (HorizontalPos == DisplayHorizontal-1)
			ClockState |= ChipsetClockState.EndOfLine;

		if (HorizontalPos == DisplayHorizontal-1 && VerticalPos == DisplayScanlines + LongFrame() - 1)
			ClockState |= ChipsetClockState.EndOfFrame;
	}

	public void UpdateClock()
	{
		if ((ClockState & ChipsetClockState.EndOfLine) != 0)
		{ 
			HorizontalPos = 0;
			VerticalPos++;
		}
		else
		{ 
			HorizontalPos++;
		}

		if ((ClockState & ChipsetClockState.EndOfFrame) != 0)
		{
			VerticalPos = 0;
			FrameCount++;
		}
	}

	public void SetClock(uint v, uint h)
	{
		HorizontalPos = h;
		//VerticalPos = v;
	}

	public void Reset()
	{
		HorizontalPos = 0;
		VerticalPos = 0;

		//cosmetic
		Tick = 0;
		FrameCount = 0;
	}

	public uint LongFrame()
	{
		return FrameCount&1;
	}

	public uint LongLine()
	{
		if (settings.VideoFormat == VideoFormat.PAL) return 0;
		return (VerticalPos & 1) ^ 1;
	}

	public bool IsAgnusSlot() 
	{
		return (HorizontalPos & 1) == 1;
	}

	public bool IsCopperSlot()
	{
		return (HorizontalPos & 1) == 0;
	}

	public bool IsCopperWaitMatchBlocked()
	{
		//todo, should this be 1,2,3 or 4?
		return HorizontalPos >= DisplayHorizontal - 4;
	}

	public void Save(JArray obj)
	{
		var jo = PersistenceManager.ToJObject(this, "chipclock");
		obj.Add(jo);
	}

	public void Load(JObject obj)
	{
		if (!PersistenceManager.Is(obj, "chipclock")) return;

		PersistenceManager.FromJObject(this, obj);
	}

	public string TimeStamp()
	{
		return $"v:{VerticalPos} h:{HorizontalPos} ({HorizontalPos:X2}) t:{Tick} f:{FrameCount}";
	}

	public override string ToString()
	{
		return $"[v:{VerticalPos,3} h:{HorizontalPos,3} ({HorizontalPos:X2})]";
	}
}
