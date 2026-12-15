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
		public int SelectionStart { get => field; set { field = value; RestartBlink(); this.Invalidate(); } } = -1;
		[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
		public int SelectionLength { get => field; set { var oldfield = field; field = value; if (oldfield != field) this.Invalidate();  } }

		private string lines = string.Empty;
		private readonly List<int> lineStarts = new List<int>();
		private ScrollBar sb = new VScrollBar();
		private Font font => this.Font;

		private int LinesPerPage => this.ClientSize.Height / font.Height;
		private float charWidth;
		private float leftPad;
		private readonly Timer blinkTimer = new Timer();
		private bool caretOn = true;
		private bool mouseDown = false;

		public VirtualTextBox()
		{
			sb.Dock = DockStyle.Right;
			sb.ValueChanged += (s, e) => this.Invalidate();
			this.Controls.Add(sb);
			this.Paint += (s, e) => DoPaint(e.Graphics);
			this.SizeChanged += (s, e) => { sb.LargeChange = LinesPerPage; this.Invalidate(); };
			this.MouseWheel += DoMouseWheel;
			this.MouseDown += DoMouseDown;
			this.MouseMove += DoMouseMove;
			this.MouseUp += DoMouseUp;

			this.GotFocus += (s, e) => RestartBlink();
			this.LostFocus += (s, e) => { blinkTimer.Stop(); caretOn = false; this.Invalidate(); mouseDown = false; };
			blinkTimer.Tick += (s, e) => { caretOn = !caretOn; this.Invalidate(); };

			this.DoubleBuffered = true;
		}

		protected override void OnCreateControl()
		{
			base.OnCreateControl();

			using (var g = CreateGraphics())
			{
				//the width of a character as the default renderer would render it
				charWidth = g.MeasureString("MM", font, int.MaxValue).Width
						- g.MeasureString("M", font, int.MaxValue).Width;

				//the difference between an unpadded character and the default-renderer padded character
				leftPad = (g.MeasureString("M", font, int.MaxValue).Width
					- g.MeasureString("M", font, int.MaxValue, StringFormat.GenericTypographic).Width) / 2.0f;
			}
		}

		private void DoMouseUp(object s, MouseEventArgs e)
		{
			mouseDown = false;
		}

		private void DoMouseDown(object s, MouseEventArgs e)
		{
			SelectionStart = GetCharIndexFromPosition(e.Location);
			SelectionLength = 0;
			mouseDown = true;
		}

		private void DoMouseMove(object s, MouseEventArgs e)
		{
			if (!mouseDown || (e.Button & MouseButtons.Left) == 0) return;

			var selectionEnd = GetCharIndexFromPosition(e.Location);
			SelectionLength = selectionEnd - SelectionStart;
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
		}

		public void DeselectAll()
		{
			SelectionStart = -1;
		}

		public int Find(string searchText, int startChar, RichTextBoxFinds options)
		{
			var compare = StringComparison.InvariantCultureIgnoreCase;
			if ((options & RichTextBoxFinds.MatchCase) != 0) compare = StringComparison.InvariantCulture;

			int i;
			if ((options & RichTextBoxFinds.Reverse) != 0)
				i = Text.LastIndexOf(searchText, startChar, compare);
			else
				i = Text.IndexOf(searchText, startChar, compare);

			if (i != -1 && (options & RichTextBoxFinds.NoHighlight) != 0)
			{
				SelectionStart = i;
				SelectionLength = searchText.Length;
			}

			return i;
		}

		public int GetCharIndexFromPosition(Point mouse)
		{
			if (mouse.X < 0) mouse.X = 0;
			if (mouse.Y < 0) mouse.Y = 0;

			int line = sb.Value + mouse.Y / font.Height;
			if (line >= lineStarts.Count) line = lineStarts.Count-1;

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
			while (end > lineStarts[i] && char.IsWhiteSpace(lines[end - 1])) end--;
			return end;
		}

		private int LineLength(int i) { return LineEnd(i) - lineStarts[i]; }

		private string GetLine(int i)
		{
			if (i < 0 || i >= lineStarts.Count) return string.Empty;
			var start = lineStarts[i];
			return lines.Substring(start, LineEnd(i) - start).TrimEnd();
		}

		private void DoPaint(Graphics g)
		{
			int selectLineStart = GetLineFromCharIndex(SelectionStart);
			int selectLineEnd = GetLineFromCharIndex(SelectionStart + SelectionLength);
			int selectStart = SelectionStart;
			int selectEnd = SelectionStart + SelectionLength;

			int caretLine = selectLineStart;

			//swap the start and end
			if (SelectionLength < 0)
			{
				var tmp = selectLineStart;
				selectLineStart = selectLineEnd;
				selectLineEnd = tmp;

				tmp = selectStart;
				selectStart = selectEnd;
				selectEnd = tmp;
			}

			var p = new PointF(0, 0);
			g.Clear(Color.White);

			var y = 0;
			for (int i = sb.Value; i < lineStarts.Count; i++)
			{
				string line = GetLine(i);
				p.X = 0;
				p.Y = y;
				
				if (i >= selectLineStart && i <= selectLineEnd)
				{
					int startColumn = 0;
					int endColumn;

					//draw the bit up to the start of selection in black
					if (i == selectLineStart)
					{ 
						startColumn = selectStart - lineStarts[selectLineStart];

						string firstBit = line.Substring(0, startColumn);

						g.DrawString(firstBit, font, Brushes.Black, p);
						p.X = ColumnToPixel(firstBit.Length) - leftPad;
					}

					//draw the bit up to the end of selection in red, then the last bit in black
					if (i == selectLineEnd)
					{
						endColumn = selectEnd - lineStarts[selectLineEnd];

						string selectedBit = line.Substring(startColumn, endColumn - startColumn);
						string lastBit = line.Substring(endColumn);

						g.DrawString(selectedBit, font, Brushes.Red, p);
						p.X += ColumnToPixel(selectedBit.Length) - leftPad;

						g.DrawString(lastBit, font, Brushes.Black, p);
					}
					//draw the bit from the start of the selection to the end in red
					else if (i == selectLineStart)
					{
						string lastBit = line.Substring(startColumn);
						g.DrawString(lastBit, font, Brushes.Red, p);
					}

					if (i != selectLineStart && i != selectLineEnd)
						g.DrawString(line, font, Brushes.Red, p);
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

				if (lines.IndexOf('\t') != -1)
					Trace.WriteLine("Tabs are not supported in VirtualTextBox");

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