using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed partial class Launcher
{
    sealed class PickerPanel : TableLayoutPanel
    {
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            foreach (Control c in Controls) {
                int top = (ClientSize.Height - c.Height) / 2;
                if (c.Top != top) c.Top = top;
            }
        }
    }
    static Button SmallButton(string text)
    {
        var button = ActionButton(text);
        button.Padding = new Padding(7, 1, 7, 1);
        button.MinimumSize = new Size(78, 28);
        button.Anchor = AnchorStyles.Right;
        button.Margin = new Padding(6,0,0,0);
        return button;
    }

    // Keep a picker and its adjacent controls on the same center line at any DPI.
    static Control PickerRow(Control field, params Control[] controls)
    {
        var row = new PickerPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = Padding.Empty,
            RowCount = 1, ColumnCount = controls.Length + 1 };
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        field.Dock = DockStyle.None;
        field.Margin = Padding.Empty;
        field.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        row.Controls.Add(field,0,0);
        for (int i = 0; i < controls.Length; i++) {
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.Controls.Add(controls[i],i+1,0);
        }
        return row;
    }

    void FitSettings(TableLayoutPanel grid)
    {
        foreach (Control item in grid.Controls)
        {
            item.Margin = new Padding(0,3,12,3);
            if (!(item is Label)) {
                item.Dock = DockStyle.None;
                item.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            }
        }
        Load += (s,e) => {
            var work = Screen.FromControl(this).WorkingArea;
            float scale;
            using (var graphics = CreateGraphics()) scale = graphics.DpiX / 96f;
            MinimumSize = Size.Empty;
            Width = Math.Min(work.Width,(int)(1180 * scale));
            PerformLayout(); settings.PerformLayout(); grid.PerformLayout();
            int required = Height - settings.ClientSize.Height + grid.Height + 4;
            MinimumSize = new Size(Math.Min(work.Width,(int)(960 * scale)),Math.Min(work.Height,required));
            Height = Math.Min(work.Height,required + (int)(18 * scale));
            Location = new Point(work.Left + (work.Width-Width)/2,work.Top + (work.Height-Height)/2);
        };
    }
}
