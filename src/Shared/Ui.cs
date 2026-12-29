using System.Drawing;
using System.Windows.Forms;
using DrawingColor = System.Drawing.Color;

namespace AcmvDoc.Dialogs;

/// <summary>Self-sizing building blocks for <see cref="ScaledDialog"/>. A weight of 0 means "as big as the content".</summary>
public static class Ui
{
    /// <summary>Dark enough to read on white; the named orange colours are not.</summary>
    public static readonly DrawingColor WarningColor = DrawingColor.FromArgb(168, 74, 0);

    /// <summary>Controls below each other. Weighted rows share the height that is left.</summary>
    public static TableLayoutPanel Rows(params (Control Control, float Weight)[] rows)
    {
        var panel = NewTable(columns: 1, rows: rows.Length, fill: rows.Any(r => r.Weight > 0));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < rows.Length; i++)
        {
            panel.RowStyles.Add(rows[i].Weight > 0 ? new RowStyle(SizeType.Percent, rows[i].Weight) : new RowStyle(SizeType.AutoSize));
            panel.Controls.Add(Stretch(rows[i].Control, rows[i].Weight > 0), 0, i);
        }
        return panel;
    }

    /// <summary>Controls beside each other, all as high as the panel. Weighted columns share the width that is left.</summary>
    public static TableLayoutPanel Columns(params (Control Control, float Weight)[] columns)
    {
        var panel = NewTable(columns.Length, rows: 1, fill: true);
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (var i = 0; i < columns.Length; i++)
        {
            panel.ColumnStyles.Add(ColumnStyleFor(columns[i].Weight));
            panel.Controls.Add(Stretch(columns[i].Control, fillHeight: true), i, 0);
        }
        return panel;
    }

    /// <summary>One line of controls, vertically centred, only as high as they need.</summary>
    public static TableLayoutPanel Line(params (Control Control, float Weight)[] controls)
    {
        var panel = NewTable(controls.Length, rows: 1, fill: false);
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        for (var i = 0; i < controls.Length; i++)
        {
            panel.ColumnStyles.Add(ColumnStyleFor(controls[i].Weight));
            controls[i].Control.Anchor = controls[i].Weight > 0 ? AnchorStyles.Left | AnchorStyles.Right : AnchorStyles.Left;
            panel.Controls.Add(controls[i].Control, i, 0);
        }
        return panel;
    }

    /// <summary>Bottom bar: extra actions on the left, the main buttons on the right.</summary>
    public static TableLayoutPanel Footer(Button[] left, Button[] right) =>
        Line([.. left.Select(b => ((Control)b, 0f)), (new Panel { Height = 1, Margin = Padding.Empty }, 100f), .. right.Select(b => ((Control)b, 0f))]);

    public static GroupBox Group(string text, Control content, bool fill = true)
    {
        var group = new GroupBox
        {
            Text = text.Replace("&", "&&"),
            Padding = new Padding(8, 4, 8, 6),
            AutoSize = !fill,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        content.Dock = fill ? DockStyle.Fill : DockStyle.Top;
        group.Controls.Add(content);
        return group;
    }

    /// <summary>Text that wraps and grows instead of being cut. "&amp;" is shown as typed.</summary>
    public static Label Text(string text, bool bold = false, DrawingColor? color = null)
    {
        var label = new Label { Text = text, AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 5, 3, 3) };
        if (bold)
            label.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
        if (color is { } c)
            label.ForeColor = c;
        return label;
    }

    public static Button Button(string text, Action? onClick = null)
    {
        var button = new Button
        {
            Text = text.Replace("&", "&&"),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(76, 28),
            Padding = new Padding(6, 1, 6, 1),
            UseVisualStyleBackColor = true
        };
        if (onClick is not null)
            button.Click += (_, _) => onClick();
        return button;
    }

    public static Button CancelButton(string text = "Cancel", DialogResult result = DialogResult.Cancel)
    {
        var button = Button(text);
        button.DialogResult = result;
        return button;
    }

    public static CheckBox Check(string text, bool isChecked) =>
        new() { Text = text.Replace("&", "&&"), AutoSize = true, Checked = isChecked };

    public static RadioButton Radio(string text, bool isChecked = false) =>
        new() { Text = text.Replace("&", "&&"), AutoSize = true, Checked = isChecked };

    public static CheckedListBox CheckedList() =>
        new() { CheckOnClick = true, IntegralHeight = false, HorizontalScrollbar = true };

    public static ComboBox Choice(int width, params string[] items)
    {
        var box = new ComboBox { Width = width, DropDownStyle = ComboBoxStyle.DropDownList };
        box.Items.AddRange(items);
        box.SelectedIndex = 0;
        return box;
    }

    public static ListView Table(params (string Header, int Width)[] columns)
    {
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true, MultiSelect = false };
        foreach (var (header, width) in columns)
            list.Columns.Add(new ColumnHeader { Text = header, Width = width, Tag = width });
        return list;
    }

    public static void SetAll(CheckedListBox list, Func<int, bool> isChecked)
    {
        for (var i = 0; i < list.Items.Count; i++)
            list.SetItemChecked(i, isChecked(i));
    }

    private static ColumnStyle ColumnStyleFor(float weight) =>
        weight > 0 ? new ColumnStyle(SizeType.Percent, weight) : new ColumnStyle(SizeType.AutoSize);

    private static Control Stretch(Control control, bool fillHeight)
    {
        control.Dock = fillHeight ? DockStyle.Fill : DockStyle.None;
        if (!fillHeight)
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        return control;
    }

    private static TableLayoutPanel NewTable(int columns, int rows, bool fill) => new()
    {
        ColumnCount = columns,
        RowCount = rows,
        Margin = Padding.Empty,
        Dock = fill ? DockStyle.Fill : DockStyle.None,
        AutoSize = !fill,
        AutoSizeMode = AutoSizeMode.GrowAndShrink
    };
}
