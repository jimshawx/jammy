using Jammy.Core.Interface.Interfaces;
using Jammy.Core.Types;
using Jammy.Core.Types.Types;
using Jammy.Extensions.Extensions;
using Microsoft.Extensions.Logging;
using System;
using System.Drawing;
using System.Text;
using System.Threading;
using System.Windows.Forms;

/*
	Copyright 2020-2025 James Shaw. All Rights Reserved.
*/

namespace Jammy.Main
{
	public class DMAExplorer
	{
		private Form form;
		private PictureBox pic;
		private const int WW = 10;
		private const int HH = 5;
		private const int NX = 228;
		private const int NY = 313;
		private ILogger logger;

		private DMAEntry[] dbg;

		public DMAExplorer(IChipsetDebugger debugger, ILogger<DMAExplorer> logger)
		{
			//this.debugger = debugger;
			this.logger = logger;

			debugger.SetDMASummaryActive(true);
			dbg = debugger.GetDMASummary();

			var ss = new SemaphoreSlim(1);
			ss.Wait();
			var t = new Thread(() =>
			{
				form = new Form { Name = "DMA", Text = "DMA", ControlBox = true, FormBorderStyle = FormBorderStyle.SizableToolWindow, MinimizeBox = true, MaximizeBox = true };
				form.ClientSize = new System.Drawing.Size(NX * WW, NY * HH);
				form.MaximumSize = form.Size;
				pic = new PictureBox { Dock = DockStyle.Fill };
				pic.Controls.Add(textBox);
				pic.Paint += Repaint;
				pic.MouseMove += MouseMove;
				form.Controls.Add(pic);

				if (form.Handle == IntPtr.Zero)
					throw new ApplicationException();

				ss.Release();

				form.Show();

				new Thread(() =>
				{
					try
					{
						for (;;)
						{
							form.Invoke(() => form.Refresh());
							Thread.Sleep(33);
						}
					}
					catch (ObjectDisposedException) { /* normal failure mode when closing */ }
					catch (Exception ex) {
						/* don't care, but something bad happened */
						logger.LogTrace(ex.ToString());
						}
					debugger.SetDMASummaryActive(false);
				}).Start();

				Application.Run(form);
			});
			t.SetApartmentState(ApartmentState.STA);
			t.Start();
			ss.Wait();
		}

		private int selectX=-1, selectY=-1;
		private Control textBox = new TextBox { Multiline = true, ReadOnly = true, Width = 200, Height = 200, Enabled = false, Font = new Font(FontFamily.GenericMonospace, 6), Visible = false };
		private StringBuilder sb = new StringBuilder();
		private void MouseMove(object sender, MouseEventArgs e)
		{
			var loc = e.Location;//form.PointToClient(e.Location);
			selectX = loc.X / WW;
			selectY = loc.Y / HH;
			
			if (selectX < 0 || selectY < 0) return;
			if (selectX >= NX) return;
			if (selectY >= NY) return;

			ref var d = ref dbg[selectX+NX*selectY];
			sb.Clear();
			sb.AppendLine($"   Type: {d.Type}");
			if (d.Type != DMAActivityType.None && d.Type != DMAActivityType.CPU)
			{
				if (d.Type != DMAActivityType.Consume)
				{ 
					sb.AppendLine($"Address: {d.Address:X8}");
					sb.AppendLine($"   Size: {d.Size}");
					sb.AppendLine($"InsAddr: {d.InsAddr:X8}");
				}
				sb.AppendLine($"    Pri: {d.Priority}");
				if (d.Type == DMAActivityType.ReadChip)
					sb.AppendLine($"    Reg: {ChipRegs.Name(d.ChipReg)}");
				if (d.Type != DMAActivityType.Consume)
				{
					if (d.Size == Core.Types.Types.Size.Long)
						sb.AppendLine($"  Value: {d.Value:X8} {d.Value.ToBin(32)} {d.Value}");
					else if (d.Size == Core.Types.Types.Size.Word)
						sb.AppendLine($"  Value: {d.Value:X4} {d.Value.ToBin(16)} {(short)d.Value}");
					else if (d.Size == Core.Types.Types.Size.Byte)
						sb.AppendLine($"  Value: {d.Value:X2} {d.Value.ToBin(8)} {(sbyte)d.Value}");
					else if (d.Size == Core.Types.Types.Size.LWord)
						sb.AppendLine($"  Value: {d.Value:X8} {d.Value.ToBin(32)} {d.Value}");
					else if (d.Size == Core.Types.Types.Size.QWord)
						sb.AppendLine($"  Value: {d.Value:X16} {d.Value.ToBin(64)} {d.Value}");
				}
			}
			else if (d.Type == DMAActivityType.CPU)
			{
				sb.AppendLine("CPU Read");
				sb.AppendLine($"Address: {d.Address:X8}");
				sb.AppendLine($"InsAddr: {d.InsAddr:X8}");
				sb.AppendLine($"  Value: {d.Value:X4} {d.Value.ToBin(16)} {(short)d.Value}");
			}
			sb.AppendLine($"      H: {selectX:X2} {selectX}");
			sb.AppendLine($"      V: {selectY:X2} {selectY}");

			textBox.SuspendLayout();

			textBox.Text = sb.ToString();
			int xx = selectX * WW;
			int yy = selectY * HH;
			if (xx + textBox.Width >= pic.Width) textBox.Left = xx - textBox.Width;
			else textBox.Left = xx;
			if (yy + textBox.Height >= pic.Height) textBox.Top = yy - textBox.Height;
			else textBox.Top = yy;
			textBox.Visible = true;

			textBox.ResumeLayout();
		}

		private readonly Brush [] dmacols =
		{
			new SolidBrush(Color.Black),//None
			new SolidBrush(Color.Red),//ReadChip
			new SolidBrush(Color.White),//WriteChip
			new SolidBrush(Color.Teal),//Consume
			new SolidBrush(Color.Green),//CPU
			new SolidBrush(Color.Pink),//ReadCPU
			new SolidBrush(Color.Yellow)//WriteCPU
		};

		private readonly Brush[] pricols =
		{
			new SolidBrush(Color.Cyan),//AUD0EN
			new SolidBrush(Color.Cyan),//AUD1EN
			new SolidBrush(Color.Cyan),//AUD2EN
			new SolidBrush(Color.Cyan),//AUD3EN
			new SolidBrush(Color.Teal),//DSKEN
			new SolidBrush(Color.DarkGreen),//SPREN
			new SolidBrush(Color.Blue),//BLTEN
			new SolidBrush(Color.Yellow),//COPEN
			new SolidBrush(Color.DarkOrange),//BPLEN
			new SolidBrush(Color.DarkGoldenrod),//DMAEN aka Refresh
		};

		private readonly Brush black = new SolidBrush(Color.Black);
		private readonly Brush white = new SolidBrush(Color.White);
		private readonly Brush grey = new SolidBrush(Color.Gray);
		private readonly Brush red = new SolidBrush(Color.Red);
		private readonly Brush blue = new SolidBrush(Color.Blue);
		private readonly Brush pink = new SolidBrush(Color.Pink);
		private readonly Brush cyan = new SolidBrush(Color.Cyan);
		private readonly Brush green = new SolidBrush(Color.Green);

		private void Repaint(object sender, PaintEventArgs e)
		{
			try { 
			var r = new Rectangle();
			r.Width = WW;
			r.Height = HH;
			for (int y = 0; y < NY; y++)
			{
				r.Y = y*HH;
				for (int x = 0; x < NX; x++)
				{
					r.X = x*WW;
					ref var d = ref dbg[x+y*NX];
					Brush col;
					switch (d.Type)
					{
						case DMAActivityType.None:
							col = black;
							break;
						case DMAActivityType.Consume:
							col = grey;
							break;
						case DMAActivityType.CPU:
						case DMAActivityType.ReadCPU:
							if ((d.Address&0xdff000) == 0xdff000)
								col = pink;
							else
								col = red;
							break;
						case DMAActivityType.WriteCPU:
							if ((d.Address & 0xdff000) == 0xdff000)
								col = cyan;
							else
								col = blue;
							break;
						case DMAActivityType.Refresh:
								col = green;
							break;
						default:
							col = pricols[(int)Math.Log2((int)d.Priority)];
							break;
					}
					e.Graphics.FillRectangle(col, r);
				}
			}
			if (selectX < 0 || selectY < 0) return;
			}
			catch (IndexOutOfRangeException ex)
			{
				logger.LogTrace(ex.ToString());
			}
		}
	}
}
