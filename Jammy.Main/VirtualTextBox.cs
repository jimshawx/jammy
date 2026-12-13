using System;
using System.Collections.Generic;
using System.ComponentModel;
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
		public int SelectionStart { get => field; set { field = value; this.Invalidate(); } } = -1;
		private int SelectionLength;

		private string lines = string.Empty;
		private readonly List<int> lineStarts = new List<int>();
		private ScrollBar sb = new VScrollBar();
		private Font font = new Font("Cascadia Mono", 7.25f);

		private int LinesPerPage => this.ClientSize.Height / font.Height;

		public VirtualTextBox()
		{
			sb.Dock = DockStyle.Right;
			sb.ValueChanged += (s, e) => this.Invalidate();
			this.Controls.Add(sb);
			this.Paint += (s, e) => Redraw(e.Graphics);
			this.SizeChanged += (s, e) => { sb.LargeChange = LinesPerPage; this.Invalidate(); };
			this.MouseWheel += DoMouseWheel;
			this.DoubleBuffered = true;
		}

		private void VirtualTextBox_MouseWheel(object sender, MouseEventArgs e)
		{
			throw new NotImplementedException();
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
			int column = 0;//mouse.X;
			return GetFirstCharIndexFromLine(line) + column;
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
			if (k < 0) k = -k - 1;
			return Math.Min(k, lineStarts.Count - 1);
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
			return lines.Substring(start, LineEnd(i) - start);
		}

		private void Redraw(Graphics g)
		{
			int selectedLine = GetLineFromCharIndex(SelectionStart);

			var p = new PointF(0, 0);
			g.Clear(Color.White);
			var y = 0;
			for (int i = sb.Value; i < lineStarts.Count; i++)
			{
				string line = GetLine(i);
				p.Y = y;
				
				if (i == selectedLine)
					g.DrawString(line, font, Brushes.Red, p);
				else
					g.DrawString(line, font, Brushes.Black, p);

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