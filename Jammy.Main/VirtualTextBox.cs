using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

/*
	Copyright 2026 James Shaw. All Rights Reserved.
*/

namespace Jammy.Main
{
	public class VirtualTextBox : UserControl
	{
		[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
		public bool DetectUrls { get; internal set; }
		[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
		public bool HideSelection { get; internal set; }
		[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
		public bool ReadOnly { get; internal set; }
		[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
		public bool WordWrap { get; internal set; }

		[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
		public int SelectionStart { get => field; set { field = value; RestartBlink(); } } = -1;
		[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
		public int SelectionLength { get => field; set { var oldfield = field; field = value; if (oldfield != field) this.Invalidate();  } }

		private string lines = string.Empty;
		private readonly List<int> lineStarts = new List<int>();
		private ScrollBar sb = new VScrollBar();
		private Font font = new Font("Cascadia Mono", 7.25f);

		private int LinesPerPage => this.ClientSize.Height / font.Height;
		private readonly float charWidth;
		private readonly float leftPad;
		private readonly Timer blinkTimer = new Timer();
		private bool caretOn = true;

		int mouseX;
		public VirtualTextBox()
		{
			sb.Dock = DockStyle.Right;
			sb.ValueChanged += (s, e) => this.Invalidate();
			this.Controls.Add(sb);
			this.Paint += (s, e) => Redraw(e.Graphics);
			this.SizeChanged += (s, e) => { sb.LargeChange = LinesPerPage; this.Invalidate(); };
			this.MouseWheel += DoMouseWheel;
			this.MouseDown += (s, e) => { SelectionStart = GetCharIndexFromPosition(e.Location); SelectionLength = 0; mouseX = e.X; /*Trace.WriteLine($"down {mouseX}");*/ };
			this.MouseMove += (s, e) => {
				if (mouseX < 0 || (e.Button & MouseButtons.Left) == 0) return;
				SelectionLength = PixelToColumn(e.X - mouseX); /*Trace.WriteLine($"SelectionLength: {SelectionLength}");*/ };
			this.MouseUp += (s, e) => { mouseX = -1; /*Trace.WriteLine("Up");*/ };

			this.GotFocus += (s, e) => RestartBlink();
			this.LostFocus += (s, e) => { blinkTimer.Stop(); caretOn = false; this.Invalidate(); };
			blinkTimer.Tick += (s, e) => { caretOn = !caretOn; this.Invalidate(); };

			this.DoubleBuffered = true;

			using (var g = CreateGraphics())
			{
				//the width of a character as the default renderer would render it
				charWidth = g.MeasureString("MM", font, int.MaxValue).Width
						- g.MeasureString("M", font, int.MaxValue).Width;

				//the difference between an unpadded character and the default renderer padded character
				leftPad = (g.MeasureString("M", font, int.MaxValue).Width
					- g.MeasureString("M", font, int.MaxValue, StringFormat.GenericTypographic).Width) / 2.0f;
			}
		}

		private float ColumnToPixel(int column)
		{
			return leftPad + column * charWidth;
		}

		private int PixelToColumn(float pixel)
		{
			return (int)((pixel - leftPad + charWidth*0.5f) / charWidth);
		}

		private void RestartBlink()
		{
			caretOn = true;
			blinkTimer.Stop();
			int blink = SystemInformation.CaretBlinkTime;
			if (blink > 0 && this.Focused) { blinkTimer.Interval = blink; blinkTimer.Start(); }
			this.Invalidate();
		}

		public void DeselectAll()
		{
			SelectionStart = -1;
		}

		public int Find(string searchText, int startChar, RichTextBoxFinds options)
		{
			var lineStart = GetLineFromCharIndex(startChar);
			var columnStart = startChar - lineStart;
			return 0;
		}

		public int GetCharIndexFromPosition(Point mouse)
		{
			int line = sb.Value + mouse.Y / font.Height;
			int column = PixelToColumn(mouse.X);
			if (column >= LineLength(line)) column = Math.Max(0, LineLength(line));

			int firstChar = GetFirstCharIndexFromLine(line);

			//Trace.WriteLine($"Mouse position: {mouse}, Line: {line}, Column: {column} fc:{firstChar}");

			if (firstChar < 0) return -1;

			return firstChar + column;
		}

		public int GetFirstCharIndexFromLine(int line)
		{
			if (line < 0 || line >= lineStarts.Count) return -1;
			return lineStarts[line];
		}

		public int GetLineFromCharIndex(int charIndex)
		{
			if (charIndex < 0) return -1;
			int k = lineStarts.BinarySearch(Math.Min(charIndex, lines.Length));
			return k >= 0 ? k : ~k - 1;
		}

		public void ScrollToCaret()
		{
			if (SelectionStart < 0) return;

			sb.Value = GetLineFromCharIndex(SelectionStart);
			this.Invalidate();
		}

		public void Select(int startChar, int length)
		{
			SelectionLength = length;
			SelectionStart = startChar;
		}

		private int LineEnd(int i)
		{
			if (i + 1 >= lineStarts.Count) return lines.Length;
			int end = lineStarts[i + 1] - 1;
			if (end > lineStarts[i] && lines[end - 1] == '\r') end--;
			return end;
		}

		private int LineLength(int i) { return LineEnd(i) - lineStarts[i]; }

		private string GetLine(int i)
		{
			if (i < 0 || i >= lineStarts.Count) return string.Empty;
			var start = lineStarts[i];
			return lines.Substring(start, LineEnd(i) - start).TrimEnd();
		}

		private void Redraw(Graphics g)
		{
			int selectedLine = GetLineFromCharIndex(SelectionStart);

			int caretLine = selectedLine;

			var p = new PointF(0, 0);
			g.Clear(Color.White);

			var y = 0;
			for (int i = sb.Value; i < lineStarts.Count; i++)
			{
				string line = GetLine(i);
				p.X = 0;
				p.Y = y;
				
				if (i == selectedLine)
				{
					try
					{
						int ss = SelectionStart;
						int sl = SelectionLength;
						int selectedColumn = ss == -1 ? 0 : ss - lineStarts[selectedLine];
						if (sl < 0 && ss != -1)
						{
							ss += sl; sl = Math.Abs(sl);
							selectedColumn = ss - lineStarts[selectedLine];
						}
						if (selectedColumn < 0) selectedColumn = 0;

						string firstBit = line.Substring(0, selectedColumn);
						int length = Math.Min(line.Length, sl);
						if (length + selectedColumn >= line.Length) length = line.Length - selectedColumn;
						//Trace.WriteLine($"{selectedColumn} {SelectionLength} {length}");
						string selectedBit = line.Substring(selectedColumn, length);
						string lastBit = line.Substring(selectedColumn + length);
						//Trace.WriteLine($"--{line}");
						//Trace.WriteLine($"++{firstBit}{selectedBit}{lastBit}");
						//Trace.WriteLine($"++{firstBit}");
						//Trace.WriteLine($"++{new string('#', firstBit.Length)}{selectedBit}");
						//Trace.WriteLine($"++{new string('#', firstBit.Length)}{new string('$', selectedBit.Length)}{lastBit}");

						g.DrawString(firstBit, font, Brushes.Black, p);
						//p.X = g.MeasureString(firstBit + '|', font, int.MaxValue).Width - g.MeasureString("|", font, int.MaxValue).Width;
						p.X = ColumnToPixel(firstBit.Length)-leftPad;
						g.DrawString(selectedBit, font, Brushes.Red, p);
						//p.X = g.MeasureString(firstBit+selectedBit+"|", font, int.MaxValue).Width - g.MeasureString("|", font, int.MaxValue).Width;
						p.X = ColumnToPixel(firstBit.Length + selectedBit.Length)-leftPad;

						g.DrawString(lastBit, font, Brushes.Black, p);

						//for (int j = 0; j < line.Length; j++)
						//	g.DrawRectangle(new Pen(Brushes.Olive), new RectangleF(ColumnToPixel(j), y, charWidth, font.Height));

						//var sf = (StringFormat)StringFormat.GenericTypographic.Clone();
						//sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
						//float ww = g.MeasureString(line, font, int.MaxValue).Width;

						//float wq = ww/Math.Max(1,line.Length);
						//Trace.WriteLine($"CC {charWidth} {wq}");

						//g.DrawRectangle(new Pen(Brushes.Purple), new RectangleF(0,y,ww,font.Height));
					}
					catch (Exception ex)
					{
						g.DrawString(line, font, Brushes.Red, p);
					}
				}
				else
				{ 
					g.DrawString(line, font, Brushes.Black, p);
				}

				if (SelectionStart >= 0 && i == caretLine && caretOn)
				{
					int col = SelectionStart - lineStarts[i];
					g.FillRectangle(Brushes.Black, ColumnToPixel(col), y, SystemInformation.CaretWidth, font.Height);
				}

				y += font.Height;
				if (y > this.Height)
					break;
			}
		}

		public override string Text
		{
			get
			{
				return lines;
			}
			set
			{
				lines = value??string.Empty;
				lineStarts.Clear();
				int i = 0;
				lineStarts.Add(0);
				while ((i = lines.IndexOf('\n', i)) >= 0) lineStarts.Add(++i);

				sb.Minimum = 0;
				sb.Maximum = lineStarts.Count - 1;
				sb.SmallChange = 1;
				sb.LargeChange = LinesPerPage;
				this.Invalidate();
			}
		}

		private int wheelDelta;

		private void DoMouseWheel(object s, MouseEventArgs e)
		{
			wheelDelta += e.Delta;
			int notches = wheelDelta / SystemInformation.MouseWheelScrollDelta;    // 120 per notch; smooth-scroll wheels send smaller steps
			if (notches == 0) return;
			wheelDelta -= notches * SystemInformation.MouseWheelScrollDelta;

			int step = SystemInformation.MouseWheelScrollLines;                    // usually 3; -1 means "one page per notch"
			if (step < 0) step = LinesPerPage;
			int maxFirst = Math.Max(0, lineStarts.Count - LinesPerPage);
			sb.Value = Math.Max(0, Math.Min(sb.Value - notches * step, maxFirst));
		}
	}
}