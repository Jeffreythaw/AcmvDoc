using System.Drawing;
using System.Windows.Forms;
using AcmvDoc.Core.AutoTag;
using AcmvDoc.Dialogs;
using WinFormsColor = System.Drawing.Color;

namespace AcmvDoc.Revit.UI;

/// <summary>
/// Compact modal dialog shown before Auto Tag starts a Revit transaction.
/// Lets the drafter choose models (when linked models have visible ACMV elements),
/// tick categories, pick loaded tag types (including multi-category tags),
/// see missing tag families upfront, optionally restrict to selected host elements,
/// and click "Tag now".
/// </summary>
public sealed class AutoTagDialog : ScaledDialog
{
    private sealed record RowBinding(
        AutoTagCategoryRowState State,
        CheckBox CheckBox,
        Label CountLabel,
        ComboBox? TagCombo,
        Label? MissingTagLabel);

    private readonly List<RowBinding> _rows = [];
    private readonly IReadOnlyList<AutoTagModelSource> _models;
    private readonly CheckedListBox? _modelsList;
    private readonly CheckBox _selectedOnlyCheck;
    private readonly Label _missingBanner;

    public bool SelectedElementsOnly => _selectedOnlyCheck.Enabled && _selectedOnlyCheck.Checked;
    public IReadOnlyList<AutoTagCategoryChoice> SelectedChoices { get; private set; } = Array.Empty<AutoTagCategoryChoice>();
    public IReadOnlySet<long> SelectedModelIds { get; private set; } = new HashSet<long> { AutoTagElementKey.HostLinkInstanceId };
    public IReadOnlyDictionary<AutoTagCategory, bool> RowCheckedStates { get; private set; } = new Dictionary<AutoTagCategory, bool>();
    public IReadOnlyDictionary<AutoTagCategory, string> RowSelectedTagKeys { get; private set; } = new Dictionary<AutoTagCategory, string>();

    public AutoTagDialog(
        string activeViewName,
        IReadOnlyList<AutoTagCategoryRowState> rows,
        int selectedHostElementCount,
        IReadOnlyList<AutoTagModelSource>? models = null,
        IReadOnlyList<string>? linkNotes = null)
        : base(
            "ACMV - Auto Tag",
            new Size(700, HasLinkedModels(models) ? 700 : 550),
            new Size(480, HasLinkedModels(models) ? 600 : 440))
    {
        ArgumentNullException.ThrowIfNull(rows);

        _models = models ?? Array.Empty<AutoTagModelSource>();
        var showModels = HasLinkedModels(_models);

        var titleLabel = Ui.Text($"View: {activeViewName}", bold: true);
        var subtitleLabel = Ui.Text("Tick the categories to tag and choose the tag type. Press Ctrl+Z in Revit to undo all tags.");

        _missingBanner = Ui.Text(string.Empty, bold: true, color: Ui.WarningColor);
        _missingBanner.Visible = false;

        Control? modelsSection = null;
        if (showModels)
        {
            _modelsList = Ui.CheckedList();
            _modelsList.MinimumSize = new Size(0, 72);
            _modelsList.Height = Math.Clamp(_models.Count * 22 + 10, 72, 112);

            foreach (var m in _models)
            {
                var label = $"{m.DisplayName} ({m.UntaggedCount} untagged)";
                _modelsList.Items.Add(label, m.DefaultChecked);
            }

            _modelsList.ItemCheck += (_, e) =>
            {
                // ItemCheck fires before the check state flips; pass the pending index/state directly.
                UpdateCounts(pendingModelIndex: e.Index, pendingModelChecked: e.NewValue == CheckState.Checked);
            };

            modelsSection = Ui.Group("Models", _modelsList, fill: false);
        }

        var grid = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = rows.Count + 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 4, 0, 4)
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(Ui.Text("Category", bold: true), 0, 0);
        grid.Controls.Add(Ui.Text("Untagged", bold: true), 1, 0);
        grid.Controls.Add(Ui.Text("Tag type", bold: true), 2, 0);

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var rowIndex = i + 1;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var check = Ui.Check(row.Info.DisplayName, row.InitialChecked);
            check.Enabled = row.HasTagLoaded;
            check.Margin = new Padding(3, 5, 10, 3);
            check.Anchor = AnchorStyles.Left;

            var countLabel = Ui.Text(row.UntaggedCountAll.ToString());
            countLabel.Margin = new Padding(6, 5, 14, 3);
            countLabel.Anchor = AnchorStyles.Right;

            ComboBox? combo = null;
            Label? missingLabel = null;
            Control tagControl;
            if (row.HasTagLoaded)
            {
                combo = new ComboBox
                {
                    DropDownStyle = ComboBoxStyle.DropDownList,
                    Anchor = AnchorStyles.Left | AnchorStyles.Right,
                    Margin = new Padding(3, 2, 3, 2)
                };
                foreach (var opt in row.AvailableTagTypes)
                    combo.Items.Add(opt.DisplayName);

                var initialIdx = row.InitialSelectedTagTypeIndex >= 0 && row.InitialSelectedTagTypeIndex < combo.Items.Count
                    ? row.InitialSelectedTagTypeIndex
                    : 0;
                combo.SelectedIndex = initialIdx;
                tagControl = combo;
            }
            else
            {
                missingLabel = Ui.Text(AutoTagCatalog.NoTagLoadedMessage, color: WinFormsColor.DimGray);
                missingLabel.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                tagControl = missingLabel;
            }

            grid.Controls.Add(check, 0, rowIndex);
            grid.Controls.Add(countLabel, 1, rowIndex);
            grid.Controls.Add(tagControl, 2, rowIndex);
            _rows.Add(new RowBinding(row, check, countLabel, combo, missingLabel));
        }

        var hasSelection = selectedHostElementCount > 0;
        _selectedOnlyCheck = Ui.Check(
            hasSelection
                ? $"Selected elements only (open model, {selectedHostElementCount} selected)"
                : "Selected elements only (open model)",
            isChecked: false);
        _selectedOnlyCheck.Enabled = hasSelection;
        _selectedOnlyCheck.Margin = new Padding(3, 8, 3, 4);
        _selectedOnlyCheck.CheckedChanged += (_, _) =>
        {
            if (_modelsList is not null)
                _modelsList.Enabled = !SelectedElementsOnly;
            UpdateCounts();
        };

        var notesText = linkNotes is { Count: > 0 }
            ? string.Join("\n", linkNotes.Take(4))
            : string.Empty;
        var notesLabel = string.IsNullOrEmpty(notesText)
            ? null
            : Ui.Text(notesText, color: WinFormsColor.DimGray);

        var btnTagNow = Ui.Button("Tag now");
        btnTagNow.Click += (_, _) => OnTagNow();

        var btnCancel = Ui.CancelButton();
        AcceptButton = btnTagNow;
        CancelButton = btnCancel;

        var layoutRows = new List<(Control Control, float Weight)>
        {
            (titleLabel, 0),
            (subtitleLabel, 0),
            (_missingBanner, 0)
        };
        if (modelsSection is not null)
            layoutRows.Add((modelsSection, 0));
        layoutRows.Add((grid, 0));
        layoutRows.Add((_selectedOnlyCheck, 0));
        if (notesLabel is not null)
            layoutRows.Add((notesLabel, 0));
        layoutRows.Add((new Panel(), 100));

        SetContent(
            Ui.Rows(layoutRows.ToArray()),
            Ui.Footer([], [btnTagNow, btnCancel]));

        UpdateCounts();
    }

    private static bool HasLinkedModels(IReadOnlyList<AutoTagModelSource>? models) =>
        models is not null && models.Any(m => !m.IsHost && m.TotalVisibleCount > 0);

    private HashSet<long> GetCheckedModelIds(int? pendingModelIndex = null, bool pendingModelChecked = false)
    {
        if (_modelsList is null)
            return new HashSet<long> { AutoTagElementKey.HostLinkInstanceId };

        var ids = new HashSet<long>();
        for (var i = 0; i < _models.Count; i++)
        {
            var isChecked = pendingModelIndex == i
                ? pendingModelChecked
                : _modelsList.GetItemChecked(i);
            if (isChecked)
                ids.Add(_models[i].LinkInstanceId);
        }

        return ids;
    }

    private int GetRowCount(AutoTagCategoryRowState state, bool selectedOnly, HashSet<long> checkedModels)
    {
        if (selectedOnly)
            return state.UntaggedCountSelected;

        if (_modelsList is null)
            return state.UntaggedCountAll;

        return state.CountForModels(checkedModels);
    }

    private void UpdateCounts(int? pendingModelIndex = null, bool pendingModelChecked = false)
    {
        var selectedOnly = SelectedElementsOnly;
        var checkedModels = GetCheckedModelIds(pendingModelIndex, pendingModelChecked);
        var missingWithElements = new List<string>();
        var missingWithoutElements = new List<string>();

        foreach (var row in _rows)
        {
            var count = GetRowCount(row.State, selectedOnly, checkedModels);
            row.CountLabel.Text = count.ToString();

            if (!row.State.HasTagLoaded)
            {
                if (count > 0)
                    missingWithElements.Add($"{row.State.Info.DisplayName} ({count})");
                else
                    missingWithoutElements.Add(row.State.Info.DisplayName);

                if (row.MissingTagLabel is not null)
                    row.MissingTagLabel.ForeColor = count > 0 ? Ui.WarningColor : WinFormsColor.DimGray;
            }
        }

        if (missingWithElements.Count > 0)
        {
            _missingBanner.Text = $"Missing tag families for untagged elements: {string.Join(", ", missingWithElements)}. Load via Insert > Load Family > Annotations.";
            _missingBanner.Visible = true;
        }
        else if (missingWithoutElements.Count > 0)
        {
            _missingBanner.Text = $"No tag family loaded for: {string.Join(", ", missingWithoutElements)} (Insert > Load Family > Annotations).";
            _missingBanner.Visible = true;
        }
        else
        {
            _missingBanner.Text = string.Empty;
            _missingBanner.Visible = false;
        }
    }

    private void OnTagNow()
    {
        var selectedOnly = SelectedElementsOnly;
        var checkedModels = GetCheckedModelIds();

        if (!selectedOnly && _modelsList is not null && checkedModels.Count == 0)
        {
            MessageBox.Show(
                this,
                "Tick at least one model under Models before clicking Tag now.",
                "ACMV - Auto Tag",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var choices = new List<AutoTagCategoryChoice>();
        var checkedStates = new Dictionary<AutoTagCategory, bool>();
        var tagKeys = new Dictionary<AutoTagCategory, string>();
        var totalUntaggedInChecked = 0;

        foreach (var row in _rows)
        {
            if (!row.State.HasTagLoaded || row.TagCombo is null)
                continue;

            var count = GetRowCount(row.State, selectedOnly, checkedModels);
            var idx = Math.Clamp(row.TagCombo.SelectedIndex, 0, row.State.AvailableTagTypes.Count - 1);
            var tagOpt = row.State.AvailableTagTypes[idx];
            tagKeys[row.State.Info.Category] = tagOpt.Key;

            if (count > 0 || row.CheckBox.Checked)
                checkedStates[row.State.Info.Category] = row.CheckBox.Checked;

            if (row.CheckBox.Checked)
            {
                choices.Add(new AutoTagCategoryChoice(row.State.Info.Category, tagOpt.SymbolId, tagOpt.Key));
                totalUntaggedInChecked += count;
            }
        }

        if (choices.Count == 0)
        {
            MessageBox.Show(
                this,
                "Tick at least one category with a loaded tag family before clicking Tag now.",
                "ACMV - Auto Tag",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        if (totalUntaggedInChecked == 0)
        {
            MessageBox.Show(
                this,
                selectedOnly
                    ? "None of the ticked categories have untagged elements in the current selection."
                    : "None of the ticked categories have untagged elements in the chosen model(s).",
                "ACMV - Auto Tag",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        SelectedChoices = choices;
        SelectedModelIds = checkedModels;
        RowCheckedStates = checkedStates;
        RowSelectedTagKeys = tagKeys;
        DialogResult = DialogResult.OK;
        Close();
    }
}
