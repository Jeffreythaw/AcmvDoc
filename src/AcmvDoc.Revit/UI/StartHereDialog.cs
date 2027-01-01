using System.Drawing;
using System.Windows.Forms;
using AcmvDoc.Core.StartHere;
using AcmvDoc.Dialogs;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.Revit.UI;

/// <summary>
/// Read-only "Start Here" overview window showing all six AcmvDoc tools, whether each is
/// Ready or Needs something, what it changes or creates, and the exact missing prerequisite.
/// Includes a "Save report" button that writes a local sanitized text report.
/// </summary>
public sealed class StartHereDialog : ScaledDialog
{
    private readonly Func<string> _onSaveReport;
    private readonly Label _saveStatusLabel;

    public StartHereDialog(
        string projectTitle,
        string activeViewSummary,
        IReadOnlyList<StartHereToolRow> rows,
        Func<string> onSaveReport)
        : base("ACMV - Start Here", new Size(980, 520), new Size(640, 340))
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(onSaveReport);

        _onSaveReport = onSaveReport;

        var headerLabel = Ui.Text($"Project: {projectTitle}   |   Active view: {activeViewSummary}", bold: true);
        var introLabel = Ui.Text(
            "This window is read-only and makes no changes to your model. Click Save report to write a diagnostic text file on this computer.");

        // Wrapped labels, not a list: a list cuts long text, and the text is the instruction.
        var table = new TableLayoutPanel
        {
            ColumnCount = 4,
            RowCount = rows.Count + 1,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.Single
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55f));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45f));

        AddRow(0, Ui.Text("Tool", bold: true), Ui.Text("Status", bold: true),
            Ui.Text("Ready / What is needed", bold: true), Ui.Text("What it changes or creates", bold: true));
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var statusColor = row.Status == StartHereStatus.Ready ? WinFormsColor.DarkGreen : Ui.WarningColor;
            AddRow(i + 1, Ui.Text(row.ToolName, bold: true), Ui.Text(row.StatusLabel, bold: true, color: statusColor),
                Ui.Text(row.Detail), Ui.Text(row.WhatItChanges, color: WinFormsColor.DimGray));
        }

        var tableArea = new Panel { AutoScroll = true };
        tableArea.Controls.Add(table);

        void AddRow(int index, params Label[] cells)
        {
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            for (var column = 0; column < cells.Length; column++)
            {
                cells[column].Anchor = column < 2 ? AnchorStyles.Left : AnchorStyles.Left | AnchorStyles.Right;
                table.Controls.Add(cells[column], column, index);
            }
        }

        var privacyLabel = Ui.Text(StartHereReportFormatter.PrivacyNotice, color: WinFormsColor.DimGray);
        _saveStatusLabel = Ui.Text(string.Empty, bold: true, color: WinFormsColor.DarkGreen);
        _saveStatusLabel.Visible = false;

        var btnSave = Ui.Button("Save report", HandleSaveReport);
        var btnClose = Ui.CancelButton("Close", DialogResult.OK);
        AcceptButton = btnClose;
        CancelButton = btnClose;

        SetContent(
            Ui.Rows(
                (headerLabel, 0),
                (introLabel, 0),
                (tableArea, 100),
                (privacyLabel, 0),
                (_saveStatusLabel, 0)),
            Ui.Footer([btnSave], [btnClose]));
    }

    private void HandleSaveReport()
    {
        try
        {
            var savedPath = _onSaveReport();
            if (!string.IsNullOrWhiteSpace(savedPath))
            {
                _saveStatusLabel.ForeColor = WinFormsColor.DarkGreen;
                _saveStatusLabel.Text = $"Saved report to: {savedPath}";
                _saveStatusLabel.Visible = true;
            }
        }
        catch (Exception ex)
        {
            _saveStatusLabel.ForeColor = WinFormsColor.DarkRed;
            _saveStatusLabel.Text = $"Could not save report: {ex.Message}";
            _saveStatusLabel.Visible = true;
        }
    }
}
