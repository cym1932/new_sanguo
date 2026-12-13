using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using Godot;

namespace CharacterEditor;

/// <summary>
/// 武将编辑器：左侧为可排序的武将表格，右侧为选中武将的详细编辑面板。
/// 数据文件默认为 ../武将数据/generals.json（相对于 MapEditor 工程）。
/// </summary>
public partial class GeneralEditor : Control
{
	private static readonly string[] AttrNames = { "统率", "武力", "智力", "政治", "魅力" };
	// 隐藏属性：0~5 的固定值，不做成长与观测
	private static readonly string[] HiddenNames = { "文化", "道德", "野心", "勇气" };
	private const int HiddenDefault = 2;
	private SpinBox[] _hiddenSpins;
	private static readonly string[] FieldNames =
	{
		"标准值", "初始值", "顶峰值", "顶峰到达时间", "上限", "衰减开始时间", "衰减结束时间", "衰减量",
		"初始均值", "初始标准差",
	};
	// 表格中“属性”列显示哪个字段（下拉框选择）
	private static readonly string[] DisplayChoices = { "标准值", "初始值", "顶峰值", "上限" };
	private static readonly int[] DisplayFieldIndex = { 0, 1, 2, 4 };

	private readonly List<GeneralRecord> _generals = new();
	private readonly List<GeneralRecord> _view = new();
	private GeneralRecord _selected;
	private bool _dirty;
	private int _sortCol = -1;
	private bool _sortAsc = true;

	private LineEdit _pathEdit;
	private LineEdit _searchEdit;
	private OptionButton _displayOpt;
	private Label _statusLabel;
	private Tree _tree;

	private Label _profileLabel;
	private LineEdit _surnameEdit;
	private LineEdit _givenEdit;
	private Label _fullNameLabel;
	private LineEdit _ziEdit;
	private TextEdit _introEdit;
	private LineEdit _birthEdit;
	private LineEdit _lifeEdit;
	private LineEdit _debutEdit;
	private LineEdit _debutAgeEdit;
	private SpinBox[,] _attrSpins;
	private Label _warnLabel;
	private Button _applyBtn;
	private Button _revertBtn;

	private Column[] _columns;

	private sealed class Column
	{
		public string Title;
		public Func<GeneralRecord, string> Text;
		public Func<GeneralRecord, IComparable> Key;
	}

	// 表格列顺序：0姓 1名 2字 3登场年龄 4出生年 5寿命 6~10五项属性 11~14隐藏属性
	public override void _Ready()
	{
		_columns = BuildColumns();
		BuildUi();
		_pathEdit.Text = DefaultDataPath();
		LoadData();
	}

	// ---------- 路径 / 读写 ----------

	private static string DefaultDataPath()
	{
		var projectDir = ProjectSettings.GlobalizePath("res://");
		return Path.GetFullPath(Path.Combine(projectDir, "..", "武将数据", "generals.json"));
	}

	private static JsonSerializerOptions JsonOptions(bool indent) => new()
	{
		WriteIndented = indent,
		PropertyNameCaseInsensitive = true,
		// 保留中文原样输出，不做 \uXXXX 转义
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
	};

	private void LoadData()
	{
		var path = _pathEdit.Text.Trim();
		if (!File.Exists(path))
		{
			SetStatus($"文件不存在：{path}", true);
			return;
		}
		try
		{
			var list = JsonSerializer.Deserialize<List<GeneralRecord>>(File.ReadAllText(path), JsonOptions(true));
			_generals.Clear();
			if (list != null) _generals.AddRange(list);
			_selected = null;
			_dirty = false;
			ClearDetail();
			Rebuild();
			SetStatus($"已加载 {_generals.Count} 名武将：{path}", false);
			GD.Print($"[GeneralEditor] loaded {_generals.Count} generals from {path}");
		}
		catch (Exception ex)
		{
			SetStatus($"加载失败：{ex.Message}", true);
		}
	}

	private void SaveData()
	{
		var path = _pathEdit.Text.Trim();
		try
		{
			var json = JsonSerializer.Serialize(_generals, JsonOptions(true));
			File.WriteAllText(path, json + "\n", new System.Text.UTF8Encoding(false));
			_dirty = false;
			SetStatus($"已保存 {_generals.Count} 名武将到 {path}", false);
		}
		catch (Exception ex)
		{
			SetStatus($"保存失败：{ex.Message}", true);
		}
	}

	private void SetStatus(string text, bool error)
	{
		_statusLabel.Text = text;
		_statusLabel.AddThemeColorOverride("font_color", error ? new Color(1f, 0.5f, 0.5f) : new Color(0.8f, 0.9f, 0.8f));
	}

	// ---------- 表格列 ----------

	private Column[] BuildColumns()
	{
		var cols = new List<Column>
		{
			new() { Title = "姓", Text = g => g.Surname ?? "", Key = g => g.Surname ?? "" },
			new() { Title = "名", Text = g => g.GivenName ?? "", Key = g => g.GivenName ?? "" },
			new() { Title = "字", Text = g => g.Zi ?? "", Key = g => g.Zi ?? "" },
			new() { Title = "登场年龄", Text = g => g.DebutAge.ToString(), Key = g => g.DebutAge },
			new() { Title = "出生年", Text = g => g.BirthYear?.ToString() ?? "", Key = g => g.BirthYear ?? int.MinValue },
			new() { Title = "寿命", Text = g => g.Lifespan?.ToString() ?? "", Key = g => g.Lifespan ?? int.MinValue },
		};
		for (int i = 0; i < AttrNames.Length; i++)
		{
			var attr = AttrNames[i];
			cols.Add(new Column
			{
				Title = attr,
				Text = g => AttrValue(g, attr).ToString(),
				Key = g => AttrValue(g, attr),
			});
		}
		// 隐藏属性同样进表格，可排序
		foreach (var hidden in HiddenNames)
		{
			cols.Add(new Column
			{
				Title = hidden,
				Text = g => HiddenValue(g, hidden).ToString(),
				Key = g => HiddenValue(g, hidden),
			});
		}
		return cols.ToArray();
	}

	private int _displayIndex => _displayOpt == null ? 0 : _displayOpt.Selected;

	private int AttrValue(GeneralRecord g, string attr)
	{
		if (g.Attributes == null || !g.Attributes.TryGetValue(attr, out var a)) return 0;
		return a.Get(DisplayFieldIndex[_displayIndex]);
	}

	private static int HiddenValue(GeneralRecord g, string name)
	{
		if (g.Hidden != null && g.Hidden.TryGetValue(name, out var v)) return v;
		return HiddenDefault;
	}

	// ---------- 表格构建与排序 ----------

	private void Rebuild()
	{
		_view.Clear();
		var keyword = _searchEdit.Text.Trim();
		foreach (var g in _generals)
		{
			if (keyword.Length == 0 || (g.Name ?? "").Contains(keyword) || (g.Zi ?? "").Contains(keyword))
				_view.Add(g);
		}

		if (_sortCol >= 0 && _sortCol < _columns.Length)
		{
			var key = _columns[_sortCol].Key;
			// 必须先物化成 List：OrderBy 是延迟求值，若先 _view.Clear() 再枚举，
			// 排序的源已经被清空，结果会是空列表（列表“消失”的 bug）。
			var sorted = _sortAsc
				? _view.OrderBy(g => key(g)).ToList()
				: _view.OrderByDescending(g => key(g)).ToList();
			_view.Clear();
			_view.AddRange(sorted);
		}

		UpdateHeaderTitles();

		_tree.Clear();
		var root = _tree.CreateItem();
		for (int row = 0; row < _view.Count; row++)
		{
			var g = _view[row];
			var item = _tree.CreateItem(root);
			for (int c = 0; c < _columns.Length; c++)
				item.SetText(c, _columns[c].Text(g));
			item.SetMetadata(0, _generals.IndexOf(g));
		}

		// 保持当前选中的武将高亮
		if (_selected != null)
			SelectInTree(_selected);
	}

	private void UpdateHeaderTitles()
	{
		for (int c = 0; c < _columns.Length; c++)
		{
			var title = _columns[c].Title;
			if (c == _sortCol) title += _sortAsc ? " ▲" : " ▼";
			_tree.SetColumnTitle(c, title);
		}
	}

	private void SelectInTree(GeneralRecord g)
	{
		var idx = _generals.IndexOf(g);
		var item = _tree.GetRoot()?.GetNextInTree();
		while (item != null)
		{
			if (item.GetMetadata(0).AsInt32() == idx)
			{
				item.Select(0);
				_tree.ScrollToItem(item);
				break;
			}
			item = item.GetNextInTree();
		}
	}

	private void OnColumnTitleClicked(long column, long mouseButton)
	{
		int c = (int)column;
		if (c < 0 || c >= _columns.Length) return;
		if (_sortCol == c) _sortAsc = !_sortAsc;
		else
		{
			_sortCol = c;
			_sortAsc = true;
		}
		Rebuild();
	}

	private void OnTreeItemSelected()
	{
		var item = _tree.GetSelected();
		if (item == null) return;
		var idx = item.GetMetadata(0).AsInt32();
		if (idx < 0 || idx >= _generals.Count) return;
		LoadDetail(_generals[idx]);
	}

	private void OnDisplayChanged(long index)
	{
		Rebuild();
	}

	private void OnSearchChanged(string text)
	{
		Rebuild();
	}

	// ---------- 详细编辑面板 ----------

	private void LoadDetail(GeneralRecord g)
	{
		_selected = g;
		_profileLabel.Text = $"成长：{GrowthTypeName(g.GrowthProfile?.Type)}　主属性：{g.GrowthProfile?.MainAttribute ?? "无"}　偏早衰退：{string.Join("、", g.GrowthProfile?.EarlyDecay ?? new List<string>())}";
		_surnameEdit.Text = g.Surname ?? "";
		_givenEdit.Text = g.GivenName ?? "";
		_fullNameLabel.Text = g.Name ?? "";
		_ziEdit.Text = g.Zi ?? "";
		_introEdit.Text = g.Intro ?? "";
		_birthEdit.Text = g.BirthYear?.ToString() ?? "";
		_lifeEdit.Text = g.Lifespan?.ToString() ?? "";
		_debutEdit.Text = g.DebutYear?.ToString() ?? "";
		_debutAgeEdit.Text = g.DebutAge.ToString();

		for (int i = 0; i < HiddenNames.Length; i++)
		{
			int v = HiddenDefault;
			if (g.Hidden != null && g.Hidden.TryGetValue(HiddenNames[i], out var hv)) v = hv;
			_hiddenSpins[i].Value = v;
		}

		for (int a = 0; a < AttrNames.Length; a++)
		{
			g.Attributes.TryGetValue(AttrNames[a], out var attr);
			attr ??= new AttrData();
			for (int f = 0; f < FieldNames.Length; f++)
				_attrSpins[f, a].Value = attr.Get(f);
		}
		_warnLabel.Text = "";
		_applyBtn.Disabled = false;
		_revertBtn.Disabled = false;
	}

	private void ClearDetail()
	{
		_profileLabel.Text = "未选择武将";
		_surnameEdit.Text = _givenEdit.Text = _ziEdit.Text = _introEdit.Text = "";
		_fullNameLabel.Text = "";
		_birthEdit.Text = _lifeEdit.Text = _debutEdit.Text = _debutAgeEdit.Text = "";
		for (int f = 0; f < FieldNames.Length; f++)
			for (int a = 0; a < AttrNames.Length; a++)
				_attrSpins[f, a].Value = 0;
		for (int i = 0; i < HiddenNames.Length; i++)
			_hiddenSpins[i].Value = HiddenDefault;
		_warnLabel.Text = "";
		_applyBtn.Disabled = true;
		_revertBtn.Disabled = true;
	}

	/// <summary>把面板内容写回选中武将（内存），不写文件。</summary>
	private void OnApply()
	{
		if (_selected == null) return;
		// 名是必填项；姓可以为空（如小乔、祝融这类无姓的名字）
		if (string.IsNullOrWhiteSpace(_givenEdit.Text))
		{
			SetStatus("名不能为空（姓可留空）", true);
			return;
		}
		if (!TryParseOptionalInt(_birthEdit.Text, out var birth)
			|| !TryParseOptionalInt(_lifeEdit.Text, out var life)
			|| !TryParseOptionalInt(_debutEdit.Text, out var debut)
			|| !int.TryParse(_debutAgeEdit.Text.Trim(), out var debutAge))
		{
			SetStatus("出生年、寿命、登场年只能填数字（留空表示未知），登场年龄也只能填数字", true);
			return;
		}

		_selected.Surname = _surnameEdit.Text.Trim();
		_selected.GivenName = _givenEdit.Text.Trim();
		_selected.Name = _selected.Surname + _selected.GivenName;
		_fullNameLabel.Text = _selected.Name;
		_selected.Zi = _ziEdit.Text.Trim();
		_selected.Intro = _introEdit.Text.Trim();
		_selected.BirthYear = birth;
		_selected.Lifespan = life;
		_selected.DebutYear = debut;
		_selected.DebutAge = debutAge;

		for (int a = 0; a < AttrNames.Length; a++)
		{
			if (!_selected.Attributes.TryGetValue(AttrNames[a], out var attr))
			{
				attr = new AttrData();
				_selected.Attributes[AttrNames[a]] = attr;
			}
			for (int f = 0; f < FieldNames.Length; f++)
				attr.Set(f, (int)_attrSpins[f, a].Value);
		}

		_selected.Hidden ??= new Dictionary<string, int>();
		for (int i = 0; i < HiddenNames.Length; i++)
			_selected.Hidden[HiddenNames[i]] = (int)_hiddenSpins[i].Value;

		_warnLabel.Text = BuildWarnings(_selected);
		_dirty = true;
		SetStatus("● 有未保存的修改（已生效，点击“保存”写入文件）", false);
		Rebuild();
	}

	private void OnRevert()
	{
		if (_selected != null) LoadDetail(_selected);
	}

	/// <summary>
	/// 整项调整：标准值、初始值、顶峰值、上限同加 delta，衰减量加 delta/5（即 ±2）。
	/// 只改面板上的数字，仍需点“应用修改”才写入数据。
	/// </summary>
	private void AdjustAttribute(int attrIndex, int delta)
	{
		foreach (int f in new[] { 0, 1, 2, 4 }) // 标准值、初始值、顶峰值、上限
		{
			var spin = _attrSpins[f, attrIndex];
			spin.Value = Math.Clamp(spin.Value + delta, spin.MinValue, spin.MaxValue);
		}
		var decay = _attrSpins[7, attrIndex]; // 衰减量
		decay.Value = Math.Clamp(decay.Value + delta / 5, 0, decay.MaxValue);
	}

	private static bool TryParseOptionalInt(string text, out int? value)
	{
		value = null;
		var t = text.Trim();
		if (t.Length == 0) return true;
		if (int.TryParse(t, out var v))
		{
			value = v;
			return true;
		}
		return false;
	}

	/// <summary>把数据里的英文成长类型翻成游戏内说法。</summary>
	private static string GrowthTypeName(string type) => type switch
	{
		"famous" => "名将",
		"generic" => "普通",
		_ => "未标注",
	};

	/// <summary>简单的数值合理性检查，只提示，不阻止保存。</summary>
	private static string BuildWarnings(GeneralRecord g)
	{
		var lines = new List<string>();
		foreach (var name in AttrNames)
		{
			if (!g.Attributes.TryGetValue(name, out var a)) continue;
			if (a.Init > a.Peak) lines.Add($"{name}：初始值不能大于顶峰值");
			if (a.Peak > a.Cap) lines.Add($"{name}：顶峰值不能大于上限");
			if (a.Standard > 1 && a.Peak >= a.Standard) lines.Add($"{name}：顶峰值应低于标准值");
			if (a.DecayEnd <= a.DecayStart) lines.Add($"{name}：衰减结束时间应晚于衰减开始时间");
			if (a.PeakAge > a.DecayStart) lines.Add($"{name}：顶峰到达时间应早于衰减开始时间");
		}
		return lines.Count == 0 ? "数值检查通过" : "注意：\n" + string.Join("\n", lines);
	}

	// ---------- UI 构建 ----------

	private void BuildUi()
	{
		SetAnchorsPreset(LayoutPreset.FullRect);

		var root = new VBoxContainer();
		root.SetAnchorsPreset(LayoutPreset.FullRect);
		AddChild(root);

		// 顶部工具栏
		var toolbar = new HBoxContainer();
		root.AddChild(toolbar);

		toolbar.AddChild(new Label { Text = "数据文件：" });
		_pathEdit = new LineEdit { SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(380, 0) };
		toolbar.AddChild(_pathEdit);

		var loadBtn = new Button { Text = "重新加载" };
		loadBtn.Pressed += LoadData;
		toolbar.AddChild(loadBtn);

		var saveBtn = new Button { Text = "保存" };
		saveBtn.Pressed += SaveData;
		toolbar.AddChild(saveBtn);

		toolbar.AddChild(new Label { Text = "  搜索：" });
		_searchEdit = new LineEdit { PlaceholderText = "名字或字", CustomMinimumSize = new Vector2(160, 0) };
		_searchEdit.TextChanged += OnSearchChanged;
		toolbar.AddChild(_searchEdit);

		toolbar.AddChild(new Label { Text = "  属性显示：" });
		_displayOpt = new OptionButton();
		for (int i = 0; i < DisplayChoices.Length; i++) _displayOpt.AddItem(DisplayChoices[i], i);
		_displayOpt.ItemSelected += OnDisplayChanged;
		toolbar.AddChild(_displayOpt);

		_statusLabel = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		toolbar.AddChild(_statusLabel);

		// 主体：左表格 + 右编辑面板
		var split = new HSplitContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SplitOffsets = new int[] { 700 } };
		root.AddChild(split);

		_tree = new Tree
		{
			HideRoot = true,
			SelectMode = Tree.SelectModeEnum.Row,
			ColumnTitlesVisible = true,
			Columns = _columns.Length,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			SizeFlagsVertical = SizeFlags.ExpandFill,
		};
		for (int c = 0; c < _columns.Length; c++) _tree.SetColumnExpand(c, c <= 2);
		_tree.ColumnTitleClicked += OnColumnTitleClicked;
		_tree.ItemSelected += OnTreeItemSelected;
		split.AddChild(_tree);

		var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(480, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
		split.AddChild(scroll);

		var detail = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		scroll.AddChild(detail);

		_profileLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
		detail.AddChild(_profileLabel);

		var basic = new GridContainer { Columns = 2 };
		detail.AddChild(basic);
		_surnameEdit = AddRow(basic, "姓（复姓如司马，无姓则留空）");
		_givenEdit = AddRow(basic, "名");
		basic.AddChild(new Label { Text = "完整姓名（自动拼接）" });
		_fullNameLabel = new Label();
		basic.AddChild(_fullNameLabel);
		_ziEdit = AddRow(basic, "字");
		_birthEdit = AddRow(basic, "出生年（留空=未知）");
		_lifeEdit = AddRow(basic, "寿命（留空=未知）");
		_debutEdit = AddRow(basic, "登场年（留空=未知）");
		_debutAgeEdit = AddRow(basic, "登场年龄");

		detail.AddChild(new Label { Text = "隐藏属性（0~5，固定值）：" });
		var hiddenGrid = new GridContainer { Columns = 4 };
		detail.AddChild(hiddenGrid);
		_hiddenSpins = new SpinBox[HiddenNames.Length];
		for (int i = 0; i < HiddenNames.Length; i++)
		{
			hiddenGrid.AddChild(new Label { Text = HiddenNames[i] });
			var spin = new SpinBox
			{
				MinValue = 0,
				MaxValue = 5,
				Step = 1,
				Rounded = true,
				Value = HiddenDefault,
				CustomMinimumSize = new Vector2(90, 0),
			};
			_hiddenSpins[i] = spin;
			hiddenGrid.AddChild(spin);
		}

		detail.AddChild(new Label { Text = "介绍：" });
		_introEdit = new TextEdit { CustomMinimumSize = new Vector2(0, 110), WrapMode = TextEdit.LineWrappingMode.Boundary };
		detail.AddChild(_introEdit);

		detail.AddChild(new Label { Text = "五围详情：" });
		var grid = new GridContainer { Columns = AttrNames.Length + 1 };
		detail.AddChild(grid);
		grid.AddChild(new Label { Text = "项目" });
		foreach (var attr in AttrNames) grid.AddChild(new Label { Text = attr });

		// 整项调整：每项属性一组 +10 / -10
		grid.AddChild(new Label { Text = "整项调整" });
		for (int a = 0; a < AttrNames.Length; a++)
		{
			int index = a;
			var box = new HBoxContainer();
			var plus = new Button { Text = "+10", CustomMinimumSize = new Vector2(46, 0) };
			plus.Pressed += () => AdjustAttribute(index, 10);
			var minus = new Button { Text = "-10", CustomMinimumSize = new Vector2(46, 0) };
			minus.Pressed += () => AdjustAttribute(index, -10);
			box.AddChild(plus);
			box.AddChild(minus);
			grid.AddChild(box);
		}

		_attrSpins = new SpinBox[FieldNames.Length, AttrNames.Length];
		for (int f = 0; f < FieldNames.Length; f++)
		{
			grid.AddChild(new Label { Text = FieldNames[f] });
			for (int a = 0; a < AttrNames.Length; a++)
			{
				var spin = new SpinBox { MinValue = -9999, MaxValue = 9999, Step = 1, Rounded = true, CustomMinimumSize = new Vector2(90, 0) };
				_attrSpins[f, a] = spin;
				grid.AddChild(spin);
			}
		}

		_warnLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
		detail.AddChild(_warnLabel);

		var btnRow = new HBoxContainer();
		detail.AddChild(btnRow);
		_applyBtn = new Button { Text = "应用修改" };
		_applyBtn.Pressed += OnApply;
		btnRow.AddChild(_applyBtn);
		_revertBtn = new Button { Text = "撤销未应用的修改" };
		_revertBtn.Pressed += OnRevert;
		btnRow.AddChild(_revertBtn);

		ClearDetail();
	}

	private static LineEdit AddRow(GridContainer grid, string label)
	{
		grid.AddChild(new Label { Text = label });
		var edit = new LineEdit { CustomMinimumSize = new Vector2(220, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill };
		grid.AddChild(edit);
		return edit;
	}
}
