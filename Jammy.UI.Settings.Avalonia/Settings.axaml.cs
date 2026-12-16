using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Jammy.Core.Types;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using Parky.Configuration.WritableJson;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

/*
	Copyright 2020-2026 James Shaw. All Rights Reserved.
*/

namespace Jammy.UI.Settings.Avalonia
{
	public partial class Settings : Window
	{
		private string configPath = "config";
		private string snapshotPath = "snapshots";

		private readonly IConfigurationRoot appConfig;

		public Settings()
		{
			InitializeComponent();
			rbSynchronous.IsEnabled = true;

			JsonConvert.DefaultSettings = () =>
			{
				var s = new JsonSerializerSettings { Formatting = Formatting.Indented };
				s.Converters.Add(new StringEnumConverter());
				s.Error = (object sender, Newtonsoft.Json.Serialization.ErrorEventArgs e) =>
				{
					//ignore all the errors
					e.ErrorContext.Handled = true;
				};
				return s;
			};

			appConfig = new ConfigurationBuilder()
				.SetBasePath(Directory.GetParent(AppContext.BaseDirectory).FullName)
				.AddWritableJsonFile("appSettings.json", false)
				.Build();

			//bind in the default settings
			BindSettings();

			//ActiveControl = btnQuickStart;
			//CancelButton = btnExit;
			//AcceptButton = btnGo;

			var snaps = Array.Empty<string>();
			try
			{
				snaps = Directory.GetFiles(snapshotPath, "snap-*.json", SearchOption.TopDirectoryOnly);
			}
			catch { }
			foreach (var snap in snaps.OrderBy(x => x))
			{
				try
				{
					//var snapName = Path.GetFileNameWithoutExtension(snap).Substring(5);
					//var config = JsonObject.Parse(File.ReadAllText(snap));
					//var df0 = Path.GetFileNameWithoutExtension(config[0]["DF0"].ToString().Replace('\\','/'));
					//cbSnapshots.Items.Add($"{snapName} {df0}");
					cbSnapshots.Items.Add($"{Path.GetFileNameWithoutExtension(snap).Substring(5)}");
				}
				catch { }
			}
			cbSnapshots.SelectedIndex = 0;

			var cfgs = Array.Empty<string>();
			try
			{
				cfgs = Directory.GetFiles(configPath, "*.cfg", SearchOption.TopDirectoryOnly);
			}
			catch { }
			foreach (var item in cfgs.Select(Path.GetFileNameWithoutExtension).OrderBy(x => x).Cast<object>())
			cbQuickStart.Items.Add(item);
			cbQuickStart.SelectedIndex = 0;//this will trigger current settings to load
		}

		private bool Default(bool? value) { return value??false; }

		public bool ConfigOK { get; set; }

		private void btnQuickStart_Click(object sender, RoutedEventArgs e)
		{
			SaveConfig("emulationSettings.json");
			ConfigOK = true;
			Close();
		}

		private void cbCPU_SelectedValueChanged(object sender, SelectionChangedEventArgs e)
		{
			if (StringFromSelection(cbSku.SelectedItem) == "MC68000")
			{
				rbNative.IsEnabled = true;
			}
			else
			{
				rbNative.IsChecked = false;
				rbNative.IsEnabled = false;
			}

			if (StringFromSelection(cbSku.SelectedItem) == "MC68000" ||
				StringFromSelection(cbSku.SelectedItem) == "MC68EC020")
			{
				rbMoira.IsEnabled = true;
			}
			else
			{
				rbMoira.IsChecked = false;
				rbMoira.IsEnabled = false;
			}

			if (StringFromSelection(cbSku.SelectedItem) == "MC68000" ||
				StringFromSelection(cbSku.SelectedItem) == "MC68EC020" ||
				StringFromSelection(cbSku.SelectedItem) == "MC68030" ||
				StringFromSelection(cbSku.SelectedItem) == "MC68040")
			{
				rbMusashiCS.IsEnabled = true;
			}
			else
			{
				rbMusashiCS.IsChecked = false;
				rbMusashiCS.IsEnabled = false;
			}

			if (!Default(rbNative.IsChecked) && !Default(rbMoira.IsChecked))
				rbMusashiCS.IsChecked = true;
		}

		private void cbChipset_SelectedValueChanged(object sender, EventArgs e)
		{
		}

		private async void btnDF0Pick_Click(object sender, RoutedEventArgs e)
		{
			await StorageProvider.OpenFilePickerAsync(
				new FilePickerOpenOptions {
					SuggestedFileName = txtDF0.Text,
					SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(appConfig["Application:Directories:GamePath"]),
					FileTypeFilter = new List<FilePickerFileType>{new FilePickerFileType("ADF Files") { Patterns = new []{"*.adf", "*.zip", "*.adz", "*.rp9", "*.dms", "*.ipf" } } }
				}).ContinueWith((t) => {
					var openFileDialog1 = t.Result;
					if (openFileDialog1.Any())
					{
						Dispatcher.UIThread.Invoke(() => {
							txtDF0.Text = openFileDialog1.First().Path.LocalPath;
							appConfig["Application:Directories:GamePath"] = Path.GetDirectoryName(txtDF0.Text);
						});
					}
				});
		}

		private async void btnDF1Pick_Click(object sender, RoutedEventArgs e)
		{
			await StorageProvider.OpenFilePickerAsync(
				new FilePickerOpenOptions
				{
					SuggestedFileName = txtDF1.Text,
					SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(appConfig["Application:Directories:GamePath"]),
					FileTypeFilter = new List<FilePickerFileType> { new FilePickerFileType("ADF Files") { Patterns = new[] { "*.adf", "*.zip", "*.adz", "*.rp9", "*.dms", "*.ipf" } } }
				}).ContinueWith((t)=>{
					var openFileDialog1 = t.Result;
					if (openFileDialog1.Any())
					{
						Dispatcher.UIThread.Invoke(() => {
							txtDF1.Text = openFileDialog1.First().Path.LocalPath;
							appConfig["Application:Directories:GamePath"] = Path.GetDirectoryName(txtDF1.Text);
						});
					}
				});
		}

		private async void btnDF2Pick_Click(object sender, RoutedEventArgs e)
		{
			await StorageProvider.OpenFilePickerAsync(
				new FilePickerOpenOptions
				{
					SuggestedFileName = txtDF2.Text,
					SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(appConfig["Application:Directories:GamePath"]),
					FileTypeFilter = new List<FilePickerFileType> { new FilePickerFileType("ADF Files") { Patterns = new[] { "*.adf", "*.zip", "*.adz", "*.rp9", "*.dms", "*.ipf" } } }
				}).ContinueWith((t) => {
					var openFileDialog1 = t.Result;
					if (openFileDialog1.Any())
					{
						Dispatcher.UIThread.Invoke(() => {
							txtDF2.Text = openFileDialog1.First().Path.LocalPath;
							appConfig["Application:Directories:GamePath"] = Path.GetDirectoryName(txtDF2.Text);
						});
					}
				});
		}

		private async void btnDF3Pick_Click(object sender, RoutedEventArgs e)
		{
			await StorageProvider.OpenFilePickerAsync(
				new FilePickerOpenOptions
				{
					SuggestedFileName = txtDF3.Text,
					SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(appConfig["Application:Directories:GamePath"]),
					FileTypeFilter = new List<FilePickerFileType> { new FilePickerFileType("ADF Files") { Patterns = new[] { "*.adf", "*.zip", "*.adz", "*.rp9", "*.dms", "*.ipf" } } }
				}).ContinueWith((t) => {
					var openFileDialog1 = t.Result;
					if (openFileDialog1.Any())
					{ 
						Dispatcher.UIThread.Invoke(() => {
							txtDF3.Text = openFileDialog1.First().Path.LocalPath;
							appConfig["Application:Directories:GamePath"] = Path.GetDirectoryName(txtDF3.Text);
						});
					}
				});
		}

		private async void btnROMPick_Click(object sender, RoutedEventArgs e)
		{
			await StorageProvider.OpenFilePickerAsync(
				new FilePickerOpenOptions
				{
					SuggestedFileName = txtKickstart.Text,
					SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(appConfig["Application:Directories:ROMPath"]),
					FileTypeFilter = new List<FilePickerFileType> { new FilePickerFileType("ROM Files") { Patterns = new[] {"*.rom"} } }
				}).ContinueWith((t) => {
					var openFileDialog1 = t.Result;
					if (openFileDialog1.Any())
					{
						Dispatcher.UIThread.Invoke(() => {
							txtKickstart.Text = openFileDialog1.First().Path.LocalPath;
							appConfig["Application:Directories:ROMPath"] = Path.GetDirectoryName(txtKickstart.Text);
						});
					}
				});
		}

		private void btnExit_Click(object sender, RoutedEventArgs e)
		{
			Close();
		}

		private void btnLoadConfig_Click(object sender, RoutedEventArgs e)
		{
			var openFileDialog1 = StorageProvider.OpenFilePickerAsync(
				new FilePickerOpenOptions
				{
					SuggestedFileName = string.Empty,
					FileTypeFilter = new List<FilePickerFileType> { new FilePickerFileType("Config Files") { Patterns = new[] {"*.cfg" } } }
				}).ContinueWith((t) => {
					var openFileDialog1 = t.Result;
					if (openFileDialog1.Any())
					{
						Dispatcher.UIThread.Invoke(() => LoadConfig(openFileDialog1.First().Path.LocalPath));
					}
				});
		}

		private void btnSaveConfig_Click(object sender, RoutedEventArgs e)
		{
			SaveConfig(null);
		}

		private void btnSaveAsConfig_Click(object sender, RoutedEventArgs e)
		{
			var openFileDialog1 = StorageProvider.OpenFilePickerAsync(
				new FilePickerOpenOptions
				{
					SuggestedFileName = string.Empty,
					FileTypeFilter = new List<FilePickerFileType> { new FilePickerFileType("Config Files") { Patterns = new[] { "*.cfg" } } }
				}).ContinueWith((t) => {
					var openFileDialog1 = t.Result;
					if (openFileDialog1.Any())
					{
						Dispatcher.UIThread.Invoke(() => SaveConfig(openFileDialog1.First().Path.LocalPath));
					}
				});
		}

		private void btnGo_Click(object sender, RoutedEventArgs e)
		{
			SaveConfig("emulationSettings.json");
			ConfigOK = true;
			Close();
		}

		private void nudFloppyCount_ValueChanged(object sender, NumericUpDownValueChangedEventArgs e)
		{
			int f = (int)nudFloppyCount.Value;
			txtDF3.IsEnabled = btnDF3Pick.IsEnabled = f >= 4;
			txtDF2.IsEnabled = btnDF2Pick.IsEnabled = f >= 3;
			txtDF1.IsEnabled = btnDF1Pick.IsEnabled = f >= 2;
		}

		private void rbNative_CheckedChanged(object sender, RoutedEventArgs e)
		{
			if (Default(rbNative.IsChecked)) cbSku.SelectedIndex = 0;
		}
		
		private void rbMoira_CheckedChanged(object sender, RoutedEventArgs e)
		{
			if (Default(rbMoira.IsChecked) && cbSku.SelectedIndex > 2) cbSku.SelectedIndex = 0;
		}

		private void btnDF0Eject_Click(object sender, RoutedEventArgs e)
		{
			txtDF0.Text = string.Empty;
		}

		private void btnDF1Eject_Click(object sender, RoutedEventArgs e)
		{
			txtDF1.Text = string.Empty;
		}

		private void btnDF2Eject_Click(object sender, RoutedEventArgs e)
		{
			txtDF2.Text = string.Empty;
		}

		private void btnDF3Eject_Click(object sender, RoutedEventArgs e)
		{
			txtDF3.Text = string.Empty;
		}

		private async void btnDH0Pick_Click(object sender, RoutedEventArgs e)
		{
			await StorageProvider.OpenFilePickerAsync(
				new FilePickerOpenOptions
				{
					SuggestedFileName = txtDH0.Text,
					SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(appConfig["Application:Directories:HDPath"]),
					FileTypeFilter = new List<FilePickerFileType> { new FilePickerFileType("HDF Files") { Patterns = new[] { "*.hdf" } } }
				}).ContinueWith((t) => {
					var openFileDialog1 = t.Result;
					if (openFileDialog1.Any())
					{
						Dispatcher.UIThread.Invoke(() => {
							txtDH0.Text = openFileDialog1.First().Path.LocalPath;
							appConfig["Application:Directories:HDPath"] = Path.GetDirectoryName(txtDH0.Text);
						});
					}
				});
		}

		private async void btnDH1Pick_Click(object sender, RoutedEventArgs e)
		{
			await StorageProvider.OpenFilePickerAsync(
				new FilePickerOpenOptions
				{
					SuggestedFileName = txtDH1.Text,
					SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(appConfig["Application:Directories:HDPath"]),
					FileTypeFilter = new List<FilePickerFileType> { new FilePickerFileType("HDF Files") { Patterns = new[] { "*.hdf" } } }
				}).ContinueWith((t) => {
					var openFileDialog1 = t.Result;
					if (openFileDialog1.Any())
					{
						Dispatcher.UIThread.Invoke(() => {
							txtDH1.Text = openFileDialog1.First().Path.LocalPath;
							appConfig["Application:Directories:HDPath"] = Path.GetDirectoryName(txtDH1.Text);
						});
					}
				});
		}

		private void btnDH0Eject_Click(object sender, RoutedEventArgs e)
		{
			txtDH0.Text = string.Empty;
		}

		private void btnDH1Eject_Click(object sender, RoutedEventArgs e)
		{
			txtDH1.Text = string.Empty;
		}

		private void nudHardDiskCount_ValueChanged(object sender, NumericUpDownValueChangedEventArgs e)
		{
			int f = (int)nudHardDiskCount.Value;
			txtDH0.IsEnabled = btnDH0Pick.IsEnabled = f > 0;
			txtDH1.IsEnabled = btnDH1Pick.IsEnabled = f > 1;
		}

		private EmulationSettings currentSettings = DefaultSettings();

		private string currentSettingsFile = "";

		private void LoadConfig(string fileName)
		{
			if (File.Exists(fileName))
			{
				string cfg = File.ReadAllText(fileName);
				currentSettings = JsonConvert.DeserializeObject<Emulation>(cfg).Settings;
				currentSettings.Snapshot = null;
				BindSettings();
				UpdateCurrentSettingFilename(fileName);
			}
		}

		private void SaveConfig(string fileName)
		{
			if (string.IsNullOrEmpty(fileName))
				fileName = currentSettingsFile;
			UnbindSettings();
			string cfg = JsonConvert.SerializeObject(new Emulation { Settings = currentSettings });
			File.WriteAllText(fileName, cfg);
			UpdateCurrentSettingFilename(fileName);
		}

		private void UpdateCurrentSettingFilename(string fileName)
		{
			if (cbQuickStart.SelectedIndex > 6 || cbQuickStart.SelectedIndex == 0)
			{
				currentSettingsFile = fileName;
				btnSaveConfig.IsEnabled = true;
			}
			else
			{
				currentSettingsFile = "";
				btnSaveConfig.IsEnabled = false;
			}
		}

		private string EncodeZorro3(string s)
		{
			if (string.IsNullOrEmpty(s)) return "0";
			return s.Replace('+', ',');
		}

		private string DecodeZorro3(string s)
		{
			if (string.IsNullOrEmpty(s)) return "0";
			return string.Join('+', s.Split(',').Select(x => ((int)Convert.ToSingle(x, CultureInfo.InvariantCulture)).ToString()));
		}

		private string EncodeZorro2(string s)
		{
			if (string.IsNullOrEmpty(s)) return "0";
			return s.Replace('+', ',');
		}

		private string DecodeZorro2(string s)
		{
			if (string.IsNullOrEmpty(s)) return "0";
			return string.Join('+', s.Split(',').Select(x => Convert.ToSingle(x, CultureInfo.InvariantCulture).ToString("0.0;0.0;0", CultureInfo.InvariantCulture)));
		}

		private ComboBoxItem SelectionFromString(ItemCollection items, string item)
		{
			return items.Cast<ComboBoxItem>().SingleOrDefault(x=>(string)x.Content == item);
		}
		private string StringFromSelection(object item)
		{
			return (string)((ComboBoxItem)item).Content;
		}

		private void BindSettings()
		{
			//put currentSettings on to the UI

			//CPU
			cbSku.SelectedItem = SelectionFromString(cbSku.Items, currentSettings.Sku.ToString());
			rbNative.IsChecked = currentSettings.CPU == CPUType.Native;
			rbMoira.IsChecked = currentSettings.CPU == CPUType.Moira;
			rbMusashiCS.IsChecked = currentSettings.CPU == CPUType.MusashiCSharp;

			rbNative.IsEnabled = currentSettings.Sku == CPUSku.MC68000;
			rbMoira.IsEnabled = currentSettings.Sku == CPUSku.MC68000 ||
								currentSettings.Sku == CPUSku.MC68EC020;
			rbMusashiCS.IsEnabled = currentSettings.Sku == CPUSku.MC68000 ||
								currentSettings.Sku == CPUSku.MC68EC020 ||
								currentSettings.Sku == CPUSku.MC68030 ||
								currentSettings.Sku == CPUSku.MC68040;

			//Chipset
			cbChipset.SelectedItem = SelectionFromString(cbChipset.Items, currentSettings.ChipSet.ToString());
			rbPAL.IsChecked = currentSettings.VideoFormat == VideoFormat.PAL;
			rbNTSC.IsChecked = currentSettings.VideoFormat == VideoFormat.NTSC;

			if (currentSettings.Sku == CPUSku.MC68000)
			{
				//We're gonna say it's an A500
				if (currentSettings.VideoFormat == VideoFormat.PAL) currentSettings.CPUFrequency = 7093790;
				if (currentSettings.VideoFormat == VideoFormat.NTSC) currentSettings.CPUFrequency = 7159090;
			}
			if (currentSettings.Sku == CPUSku.MC68EC020)
			{
				//We're gonna say it's an A1200
				if (currentSettings.VideoFormat == VideoFormat.PAL) currentSettings.CPUFrequency = 14180000;
				if (currentSettings.VideoFormat == VideoFormat.NTSC) currentSettings.CPUFrequency = 14320000;
			}
			else if (currentSettings.Sku == CPUSku.MC68030 || currentSettings.Sku == CPUSku.MC68040)
			{
				//We're gonna say it's an A3000/4000 25MHz
				if (currentSettings.VideoFormat == VideoFormat.PAL) currentSettings.CPUFrequency = 25000000;
				if (currentSettings.VideoFormat == VideoFormat.NTSC) currentSettings.CPUFrequency = 25000000;
			}
			//todo: until all the code understands this (e.g. CIA timers think they run 1/10th CPU speed)
			currentSettings.CPUFrequency = 7093790;

			//Memory
			dudChipRAM.SelectedItem = SelectionFromString(dudChipRAM.Items, currentSettings.ChipMemory.ToString("0.0;0.0;0", CultureInfo.InvariantCulture));
			dudCPUSlot.SelectedItem = SelectionFromString(dudCPUSlot.Items, currentSettings.CPUSlotMemory.ToString());
			dudMotherboard.SelectedItem = SelectionFromString(dudMotherboard.Items, currentSettings.MotherboardMemory.ToString());
			dudTrapdoor.SelectedItem = SelectionFromString(dudTrapdoor.Items, currentSettings.TrapdoorMemory.ToString("0.0;0.0;0", CultureInfo.InvariantCulture));
			dudZ2.SelectedItem = SelectionFromString(dudZ2.Items, DecodeZorro2(currentSettings.ZorroIIMemory));
			dudZ3.SelectedItem = SelectionFromString(dudZ3.Items, DecodeZorro3(currentSettings.ZorroIIIMemory));

			//Floppies
			txtDF0.Text = currentSettings.DF0;
			txtDF1.Text = currentSettings.DF1;
			txtDF2.Text = currentSettings.DF2;
			txtDF3.Text = currentSettings.DF3;
			nudFloppyCount.Value = Math.Max(1, currentSettings.FloppyCount);
			txtDF3.IsEnabled = btnDF3Pick.IsEnabled = nudFloppyCount.Value >= 4;
			txtDF2.IsEnabled = btnDF2Pick.IsEnabled = nudFloppyCount.Value >= 3;
			txtDF1.IsEnabled = btnDF1Pick.IsEnabled = nudFloppyCount.Value >= 2;

			//Hard Disk
			cbDiskController.SelectedItem = SelectionFromString(cbDiskController.Items, currentSettings.DiskController.ToString());
			nudHardDiskCount.Value = currentSettings.HardDiskCount;
			txtDH0.IsEnabled = btnDH0Pick.IsEnabled = nudHardDiskCount.Value > 0;
			txtDH1.IsEnabled = btnDH1Pick.IsEnabled = nudHardDiskCount.Value > 1;
			txtDH0.Text = currentSettings.DH0;
			txtDH1.Text = currentSettings.DH1;

			//Folders
			nudFolderCount.Value = currentSettings.FolderCount;
			txtFolder0.IsEnabled = btnFolder0Pick.IsEnabled = nudFolderCount.Value > 0;
			txtFolder1.IsEnabled = btnFolder1Pick.IsEnabled = nudFolderCount.Value > 1;
			txtFolder0.Text = currentSettings.Folder0;
			txtFolder1.Text = currentSettings.Folder1;

			//Kickstart
			txtKickstart.Text = currentSettings.KickStart;

			//Misc.
			cbAudio.IsChecked = currentSettings.Audio != AudioDriver.Null;

			//Debugging
			cbDebugging.IsChecked = currentSettings.Debugger.IsEnabled();
			cbTrace.IsChecked = currentSettings.Tracer.IsEnabled();

			//Blitter
			rbImmediate.IsChecked = currentSettings.BlitterMode == BlitterMode.Immediate;
			rbSynchronous.IsChecked = currentSettings.BlitterMode == BlitterMode.Synchronous;

			//Floppy Speed
			rbFloppyAccurate.IsChecked = true;//currentSettings.FloppySpeed == FloppySpeed.CycleExact;
			rbFloppyAccurate.IsEnabled = false;
			rbFloppyFast.IsEnabled = false;
		}

		private void UnbindSettings()
		{
			//fill currentSettings from the UI;

			//CPU
			currentSettings.Sku = Enum.Parse<CPUSku>(StringFromSelection(cbSku.SelectedItem));
			currentSettings.CPU = Default(rbMusashiCS.IsChecked) ? CPUType.MusashiCSharp : ( Default(rbMoira.IsChecked) ? CPUType.Moira : CPUType.Native);
			currentSettings.AddressBits = (currentSettings.Sku == CPUSku.MC68030
										|| currentSettings.Sku == CPUSku.MC68040) ? 32 : 24;

			//Chipset
			currentSettings.ChipSet = Enum.Parse<ChipSet>(StringFromSelection(cbChipset.SelectedItem));
			currentSettings.VideoFormat = Default(rbNTSC.IsChecked) ? VideoFormat.NTSC : VideoFormat.PAL;

			//Memory
			currentSettings.ChipMemory = Convert.ToSingle(StringFromSelection(dudChipRAM.SelectedItem), CultureInfo.InvariantCulture);
			currentSettings.CPUSlotMemory = Convert.ToSingle(StringFromSelection(dudCPUSlot.SelectedItem), CultureInfo.InvariantCulture);
			currentSettings.MotherboardMemory = Convert.ToSingle(StringFromSelection(dudMotherboard.SelectedItem), CultureInfo.InvariantCulture);
			currentSettings.TrapdoorMemory = Convert.ToSingle(StringFromSelection(dudTrapdoor.SelectedItem), CultureInfo.InvariantCulture);
			currentSettings.ZorroIIMemory = EncodeZorro2(StringFromSelection(dudZ2.SelectedItem));
			currentSettings.ZorroIIIMemory = EncodeZorro3(StringFromSelection(dudZ3.SelectedItem));

			//Floppies
			currentSettings.DF0 = txtDF0.Text;
			currentSettings.DF1 = txtDF1.Text;
			currentSettings.DF2 = txtDF2.Text;
			currentSettings.DF3 = txtDF3.Text;
			currentSettings.FloppyCount = (int)nudFloppyCount.Value;

			//Hard Disk
			currentSettings.DiskController = Enum.Parse<DiskController>(StringFromSelection(cbDiskController.SelectedItem));
			currentSettings.HardDiskCount = (int)nudHardDiskCount.Value;
			currentSettings.DH0 = txtDH0.Text;
			currentSettings.DH1 = txtDH1.Text;

			//Folders
			currentSettings.FolderCount = (int)nudFolderCount.Value;
			currentSettings.Folder0 = txtFolder0.Text;
			currentSettings.Folder1 = txtFolder1.Text;

			//Kickstart
			currentSettings.KickStart = txtKickstart.Text;

			//Get the Kickstart CRC for identification
			try {
				var rom = File.ReadAllBytes(Path.Combine("roms", currentSettings.KickStart));
				var c = rom.Skip(rom.Length - 24).Take(4).Select(x => (uint)x).ToArray();
				uint crc = c[3] | (c[2] << 8) | (c[1] << 16) | (c[0] << 24);
				currentSettings.KickStartDisassembly = $"{crc:X8}";
			}
			catch
			{
				currentSettings.KickStart = null;
				currentSettings.KickStartDisassembly = null;
			}

			//Misc.
			currentSettings.Audio = Default(cbAudio.IsChecked) ? AudioDriver.XAudio2 : AudioDriver.Null;

			//Debugging
			currentSettings.Debugger = Default(cbDebugging.IsChecked) ? Feature.Enabled : Feature.Disabled;
			currentSettings.Tracer = Default(cbTrace.IsChecked) ? Feature.Enabled : Feature.Disabled;

			//Blitter
			currentSettings.BlitterMode = Default(rbImmediate.IsChecked) ? BlitterMode.Immediate : BlitterMode.Synchronous;

			//Floppy Speed
			currentSettings.FloppySpeed = Default(rbFloppyAccurate.IsChecked) ? FloppySpeed.CycleExact : FloppySpeed.Immediate;
		}

		private static EmulationSettings DefaultSettings()
		{
			return new EmulationSettings { ChipMemory = 0.5f };
		}

		public class Emulation
		{
			[JsonProperty("Emulation")]
			public EmulationSettings Settings { get; set; }
		}

		private void cbQuickStart_SelectedValueChanged(object sender, SelectionChangedEventArgs e)
		{
			SetQuickStart();
		}

		private void SetQuickStart()
		{
			/*
			A500, 512KB+512KB, OCS, KS1.3
			A500+, 1MB+1MB, ECS, KS2.04
			A600, 1MB, ECS, KS2.05
			A1200, 2MB, AGA, KS3.1
			A3000, 1MB+256MB, ECS, KS3.1
			A4000, 2MB+16MB+256MB, AGA, KS3.1
			*/
			string[] disks = { currentSettings.DF0, currentSettings.DF1, currentSettings.DF2, currentSettings.DF3 };
			switch (cbQuickStart.SelectedIndex)
			{
				case 0:
					LoadConfig("emulationSettings.json");
					btnSaveConfig.IsEnabled = true;
					break;

				//A500
				case 1:
					currentSettings = new EmulationSettings();
					currentSettings.ChipMemory = 0.5f;
					currentSettings.AddressBits = 24;
					currentSettings.TrapdoorMemory = 0.5f;
					currentSettings.ChipSet = ChipSet.OCS;
					currentSettings.Audio = AudioDriver.XAudio2;
					currentSettings.FloppyCount = 1;
					currentSettings.FloppySpeed = FloppySpeed.CycleExact;
					currentSettings.KickStart = "kick13.rom";
					currentSettings.HardDiskCount = 0;
					currentSettings.FolderCount = 0;
					currentSettings.CPU = CPUType.Moira;
					currentSettings.Sku = CPUSku.MC68000;
					currentSettings.BlitterMode = BlitterMode.Synchronous;
					currentSettings.DF0 = disks[0];
					currentSettings.DF1 = disks[1];
					currentSettings.DF2 = disks[2];
					currentSettings.DF3 = disks[3];
					BindSettings();
					btnSaveConfig.IsEnabled = false;
					break;

				//A500+
				case 2:
					currentSettings = new EmulationSettings();
					currentSettings.ChipMemory = 1.0f;
					currentSettings.AddressBits = 24;
					currentSettings.TrapdoorMemory = 1.0f;
					currentSettings.ChipSet = ChipSet.ECS;
					currentSettings.Audio = AudioDriver.XAudio2;
					currentSettings.FloppyCount = 1;
					currentSettings.FloppySpeed = FloppySpeed.CycleExact;
					currentSettings.KickStart = "kick204.rom";
					currentSettings.HardDiskCount = 0;
					currentSettings.FolderCount = 0;
					currentSettings.CPU = CPUType.Moira;
					currentSettings.Sku = CPUSku.MC68000;
					currentSettings.BlitterMode = BlitterMode.Synchronous;
					currentSettings.DF0 = disks[0];
					currentSettings.DF1 = disks[1];
					currentSettings.DF2 = disks[2];
					currentSettings.DF3 = disks[3];
					BindSettings();
					btnSaveConfig.IsEnabled = false;
					break;

				//A600
				case 3:
					currentSettings = new EmulationSettings();
					currentSettings.ChipMemory = 1.0f;
					currentSettings.AddressBits = 24;
					currentSettings.ChipSet = ChipSet.ECS;
					currentSettings.DiskController = DiskController.A600_A1200;
					currentSettings.Audio = AudioDriver.XAudio2;
					currentSettings.FloppyCount = 1;
					currentSettings.FloppySpeed = FloppySpeed.CycleExact;
					currentSettings.KickStart = "kick205.rom";
					currentSettings.HardDiskCount = 0;
					currentSettings.FolderCount = 0;
					currentSettings.CPU = CPUType.Moira;
					currentSettings.Sku = CPUSku.MC68000;
					currentSettings.BlitterMode = BlitterMode.Synchronous;
					currentSettings.DF0 = disks[0];
					currentSettings.DF1 = disks[1];
					currentSettings.DF2 = disks[2];
					currentSettings.DF3 = disks[3];
					BindSettings();
					btnSaveConfig.IsEnabled = false;
					break;

				//A1200
				case 4:
					currentSettings = new EmulationSettings();
					currentSettings.ChipMemory = 2.0f;
					currentSettings.AddressBits = 24;
					currentSettings.ChipSet = ChipSet.AGA;
					currentSettings.DiskController = DiskController.A600_A1200;
					currentSettings.Audio = AudioDriver.XAudio2;
					currentSettings.FloppyCount = 1;
					currentSettings.FloppySpeed = FloppySpeed.CycleExact;
					currentSettings.KickStart = "kick31_a1200.rom";
					currentSettings.HardDiskCount = 0;
					currentSettings.FolderCount = 0;
					currentSettings.CPU = CPUType.Moira;
					currentSettings.Sku = CPUSku.MC68EC020;
					currentSettings.BlitterMode = BlitterMode.Synchronous;
					currentSettings.DF0 = disks[0];
					currentSettings.DF1 = disks[1];
					currentSettings.DF2 = disks[2];
					currentSettings.DF3 = disks[3];
					BindSettings();
					btnSaveConfig.IsEnabled = false;
					break;

				//A3000
				case 5:
					currentSettings = new EmulationSettings();
					currentSettings.CPU = CPUType.MusashiCSharp;
					currentSettings.Sku = CPUSku.MC68030;
					currentSettings.ChipMemory = 1.0f;
					currentSettings.MotherboardMemory = 16;
					currentSettings.ZorroIIIMemory = "256";
					currentSettings.AddressBits = 32;
					currentSettings.ChipSet = ChipSet.ECS;
					currentSettings.DiskController = DiskController.A3000;
					currentSettings.Audio = AudioDriver.XAudio2;
					currentSettings.FloppyCount = 1;
					currentSettings.FloppySpeed = FloppySpeed.CycleExact;
					currentSettings.KickStart = "kick31_a3000.rom";
					currentSettings.HardDiskCount = 0;
					currentSettings.FolderCount = 0;
					currentSettings.BlitterMode = BlitterMode.Synchronous;
					currentSettings.DF0 = disks[0];
					currentSettings.DF1 = disks[1];
					currentSettings.DF2 = disks[2];
					currentSettings.DF3 = disks[3];
					BindSettings();
					btnSaveConfig.IsEnabled = false;
					break;

				//A4000
				case 6:
					currentSettings = new EmulationSettings();
					currentSettings.CPU = CPUType.MusashiCSharp;
					currentSettings.Sku = CPUSku.MC68040;
					currentSettings.ChipMemory = 2.0f;
					currentSettings.MotherboardMemory = 16;
					currentSettings.ZorroIIIMemory = "256";
					currentSettings.AddressBits = 32;
					currentSettings.ChipSet = ChipSet.AGA;
					currentSettings.DiskController = DiskController.A4000;
					currentSettings.Audio = AudioDriver.XAudio2;
					currentSettings.FloppyCount = 1;
					currentSettings.FloppySpeed = FloppySpeed.CycleExact;
					currentSettings.KickStart = "kick31_a4000.rom";
					currentSettings.HardDiskCount = 0;
					currentSettings.FolderCount = 0;
					currentSettings.BlitterMode = BlitterMode.Synchronous;
					currentSettings.DF0 = disks[0];
					currentSettings.DF1 = disks[1];
					currentSettings.DF2 = disks[2];
					currentSettings.DF3 = disks[3];
					BindSettings();
					btnSaveConfig.IsEnabled = false;
					break;

				default:
					string path = Path.Combine("config", StringFromSelection(cbQuickStart.SelectedItem));
					path = Path.ChangeExtension(path, "cfg");
					LoadConfig(path);
					btnSaveConfig.IsEnabled = true;
					break;
			}
		}

		private void cbSnapshots_SelectedValueChanged(object sender, SelectionChangedEventArgs e)
		{
			if (cbSnapshots.SelectedIndex == 0) return;

			try
			{
				//load the config
				//string snap = $"snap-{((string)cbSnapshots.SelectedItem).Split(' ')[0]}.json";
				string snap = $"snap-{((string)cbSnapshots.SelectedItem)}.json";

				currentSettings = JArray.Parse(File.ReadAllText(Path.Combine(snapshotPath, snap)))[0].ToObject<EmulationSettings>();
				BindSettings();
				currentSettings.Snapshot = snap;

				//Go!
				SaveConfig("emulationSettings.json");
				ConfigOK = true;
				Close();
			}
			catch { }
		}

		private void nudFolderCount_ValueChanged(object sender, NumericUpDownValueChangedEventArgs e)
		{
			int f = (int)nudFolderCount.Value;
			txtFolder0.IsEnabled = btnFolder0Pick.IsEnabled = f > 0;
			txtFolder1.IsEnabled = btnFolder1Pick.IsEnabled = f > 1;
		}

		private async void btnFolder0Pick_Click(object sender, RoutedEventArgs e)
		{
			await StorageProvider.OpenFolderPickerAsync(
				new FolderPickerOpenOptions
				{
					SuggestedFileName = txtFolder0.Text,
					AllowMultiple = false
				}).ContinueWith((t) => {
					var folderBrowserDialog1 = t.Result;
					if (folderBrowserDialog1.Any())
					{
						Dispatcher.UIThread.Invoke(() => {
							txtFolder0.Text = folderBrowserDialog1.First().Path.LocalPath;
						});
					}
				});
		}

		private void btnFolder0Eject_Click(object sender, RoutedEventArgs e)
		{
			txtFolder0.Text = string.Empty;
		}

		private async void btnFolder1Pick_Click(object sender, RoutedEventArgs e)
		{
			await StorageProvider.OpenFolderPickerAsync(
				new FolderPickerOpenOptions
				{
					SuggestedFileName = txtFolder1.Text,
					AllowMultiple = false
				}).ContinueWith((t) => {
					var folderBrowserDialog1 = t.Result;
					if (folderBrowserDialog1.Any())
					{
						Dispatcher.UIThread.Invoke(() => {
							txtFolder1.Text = folderBrowserDialog1.First().Path.LocalPath;
						});
					}
				});
		}

		private void btnFolder1Eject_Click(object sender, RoutedEventArgs e)
		{
			txtFolder1.Text = string.Empty;
		}

		private void cbDiskController_SelectedValueChanged(object sender, SelectionChangedEventArgs e)
		{
			if (StringFromSelection(cbDiskController.SelectedItem) == "A3000")
			{
				nudHardDiskCount.Value = 0;
				nudHardDiskCount.IsEnabled = false;
			}
			else
			{
				nudHardDiskCount.IsEnabled = true;
			}
		}
	}
}