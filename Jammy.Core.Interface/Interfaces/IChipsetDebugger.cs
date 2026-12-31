using Jammy.Core.Types.Types;

/*
	Copyright 2020-2026 James Shaw. All Rights Reserved.
*/

namespace Jammy.Core.Interface.Interfaces
{
	public interface IChipsetDebugger : IEmulate
	{
		char[] fetch { get; }
		char[] write { get; }
		char[] activity { get; }
		int dbugLine { get; }
		byte bitplaneMask { get; }
		byte bitplaneMod { get; }
		bool dbug { get; set; }
		int dma { get; set; }
		int ddfSHack { get; }
		int ddfEHack { get; }
		int diwSHack { get; }
		int diwEHack { get; }
		int ddfStrt { get; set; }
		int ddfStop { get; set; }
		int bplDelayHack { get; set; }
		int vhposFix { get; }
		int xmatchDif { get; }
		int deniseHpos { get; }
		bool breakNext { get; set; }
		int dbug_timing_fullwait { get; }
		int dbug_timing_metwait { get; }
		int dbug_timing_copjmp { get; }
		void SetDMAActivity(DMAActivity activity);
		DMAEntry[] GetDMASummary();
		void SetDMASummaryActive(bool active);
		void Init(IChips chips);
		void SetColor(int index, uint rgb);
		int GetDebugLocation();
		uint[] GetDebugPalette();
		string GetOverlayText();
	}

	public interface IDebugKeyboard { }

	public interface IDebugKeys
	{
		void DebugKeyUp(int obj);
		void DebugKeyDown(int obj);
	}
}
