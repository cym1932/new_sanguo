using System;
using Godot;

namespace MapEditor3D;

/// <summary>编辑器界面（代码构建，左侧面板）。</summary>
public partial class Map3DRoot
{
	private Label _statusLabel;
	private Label _infoLabel;
	private OptionButton _toolOpt;
	private OptionButton _terrainOpt;
	private OptionButton _heightOpt;
	private SpinBox _radiusSpin;
	private CheckBox _propsCheck;
	private CheckBox _labelsCheck;
	private LineEdit _cityNameEdit;
	private SpinBox _cityLevelSpin;
	private SpinBox _cityWSpin;
	private SpinBox _cityHSpin;
	private CheckBox _cityCapitalCheck;
	private Button _cityApplyBtn;
	private Button _cityMoveBtn;
	private Button _cityDeleteBtn;

	private static readonly int[] HeightValues = { 0, 1, 2, 3, 4, 5, 6, 10 };

	private void BuildUi()
	{
		var layer = new CanvasLayer { Name = "UI", Layer = 10 };
		AddChild(layer);

		var panel = new PanelContainer { Position = new Vector2(8, 8) };
		layer.AddChild(panel);

		var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(310, 880) };
		panel.AddChild(scroll);

		var box = new VBoxContainer { CustomMinimumSize = new Vector2(290, 0) };
		scroll.AddChild(box);

		_statusLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, Text = "正在初始化..." };
		box.AddChild(_statusLabel);
		box.AddChild(new HSeparator());

		// ---- 工具 ----
		box.AddChild(Title("工具"));
		_toolOpt = new OptionButton();
		_toolOpt.AddItem("查看 / 选择格子", 0);
		_toolOpt.AddItem("地形画笔", 1);
		_toolOpt.AddItem("高度画笔", 2);
		_toolOpt.AddItem("新建城池（点格子）", 3);
		_toolOpt.ItemSelected += i => SetTool((ToolMode)(int)i);
		box.AddChild(_toolOpt);

		// ---- 画笔 ----
		box.AddChild(Title("画笔"));
		_terrainOpt = new OptionButton();
		for (int i = 0; i < MapData.TerrainNames.Length; i++)
			_terrainOpt.AddItem(MapData.TerrainNames[i], i);
		_terrainOpt.ItemSelected += i => _terrainValue = (int)i;
		box.AddChild(Row("地形", _terrainOpt));

		_heightOpt = new OptionButton();
		for (int i = 0; i < HeightValues.Length; i++)
		{
			int v = HeightValues[i];
			_heightOpt.AddItem(v == 10 ? "10 高原" : $"{v} 级", i);
		}
		_heightOpt.Selected = 3;
		_heightOpt.ItemSelected += i => _heightValue = HeightValues[(int)i];
		box.AddChild(Row("高度", _heightOpt));

		_radiusSpin = MakeSpin(1, 40, _brushSize);
		_radiusSpin.ValueChanged += v => _brushSize = (int)v;
		box.AddChild(Row("边长(格)", _radiusSpin));

		// ---- 显示 ----
		box.AddChild(Title("显示"));
		_propsCheck = new CheckBox { Text = "显示地形装饰", ButtonPressed = true };
		_propsCheck.Toggled += on =>
		{
			_peakMmi.Visible = on;
			_rockMmi.Visible = on;
		};
		box.AddChild(_propsCheck);
		_labelsCheck = new CheckBox { Text = "显示城名（近景）", ButtonPressed = true };
		box.AddChild(_labelsCheck);

		// ---- 文件 ----
		var fileRow = new HBoxContainer();
		var saveBtn = new Button { Text = "保存", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		saveBtn.Pressed += SaveData;
		var reloadBtn = new Button { Text = "重新载入", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		reloadBtn.Pressed += LoadData;
		fileRow.AddChild(saveBtn);
		fileRow.AddChild(reloadBtn);
		box.AddChild(fileRow);

		box.AddChild(new HSeparator());

		// ---- 格子信息 ----
		box.AddChild(Title("格子信息"));
		_infoLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, Text = "未选中格子。" };
		box.AddChild(_infoLabel);

		box.AddChild(new HSeparator());

		// ---- 城池编辑 ----
		box.AddChild(Title("城池编辑（先在“查看”工具下选中城池）"));
		_cityNameEdit = new LineEdit { PlaceholderText = "城名" };
		box.AddChild(Row("名称", _cityNameEdit));
		_cityLevelSpin = MakeSpin(1, 10, 3);
		box.AddChild(Row("等级", _cityLevelSpin));
		_cityWSpin = MakeSpin(1, 64, 2);
		box.AddChild(Row("宽(格)", _cityWSpin));
		_cityHSpin = MakeSpin(1, 64, 2);
		box.AddChild(Row("高(格)", _cityHSpin));
		_cityCapitalCheck = new CheckBox { Text = "都城（治所）" };
		box.AddChild(_cityCapitalCheck);

		_cityApplyBtn = new Button { Text = "应用修改", Disabled = true };
		_cityApplyBtn.Pressed += OnCityApply;
		box.AddChild(_cityApplyBtn);
		_cityMoveBtn = new Button { Text = "移到选中格", Disabled = true };
		_cityMoveBtn.Pressed += OnCityMove;
		box.AddChild(_cityMoveBtn);
		_cityDeleteBtn = new Button { Text = "删除城池", Disabled = true };
		_cityDeleteBtn.Pressed += OnCityDelete;
		box.AddChild(_cityDeleteBtn);

		box.AddChild(new HSeparator());
		box.AddChild(new Label
		{
			AutowrapMode = TextServer.AutowrapMode.WordSmart,
			Text = "操作：画笔工具下左键按住拖动=连续涂抹；其他工具下左键点击/长按=选格或新建，左键拖动（移动超10像素）=平移；右键拖动=平移；中键拖动=旋转视角；" +
				   "WASD/方向键=平移；Q/E=旋转；滚轮=缩放。",
		});
	}

	private void SetTool(ToolMode t)
	{
		_tool = t;
		string hint = t switch
		{
			ToolMode.Inspect => "查看：左键点击或长按选格；落在城池上会选中该城。",
			ToolMode.TerrainBrush => "地形画笔：左键按住拖动连续涂抹所选地形（正方形画笔，边长见“边长”）。",
			ToolMode.HeightBrush => "高度画笔：左键按住拖动连续设置所选高度等级（正方形画笔，边长见“边长”）。",
			ToolMode.NewCity => "新建城池：左键点击格子新建一座城池。",
			_ => "",
		};
		SetStatus(hint);
	}

	private void RefreshCityPanel()
	{
		if (_cityNameEdit == null)
			return;

		bool has = _selCity != null;
		_cityApplyBtn.Disabled = !has;
		_cityDeleteBtn.Disabled = !has;
		_cityMoveBtn.Disabled = !has || _selCx < 0;
		_cityNameEdit.Editable = has;
		if (!has)
		{
			_cityNameEdit.Text = "";
			_cityCapitalCheck.ButtonPressed = false;
			return;
		}

		_cityNameEdit.Text = _selCity.Name;
		_cityLevelSpin.Value = _selCity.Level;
		_cityWSpin.Value = _selCity.SizeW;
		_cityHSpin.Value = _selCity.SizeH;
		_cityCapitalCheck.ButtonPressed = _selCity.IsCapital;
	}

	private void OnCityApply()
	{
		if (_selCity == null)
			return;

		string name = _cityNameEdit.Text.Trim();
		_selCity.Name = string.IsNullOrEmpty(name) ? "未命名" : name;
		_selCity.Level = (byte)(int)_cityLevelSpin.Value;
		_selCity.SizeW = (byte)(int)_cityWSpin.Value;
		_selCity.SizeH = (byte)(int)_cityHSpin.Value;
		_selCity.IsCapital = _cityCapitalCheck.ButtonPressed;
		RebuildCities();
		RefreshSelection();
		SetStatus($"已应用城池「{_selCity.Name}」的修改。");
	}

	private void OnCityMove()
	{
		if (_selCity == null || _selCx < 0)
			return;

		_selCity.LonIdx = (ushort)_selCx;
		_selCity.LatIdx = (ushort)_selLat;
		_data.AssignNearestCommandery(_selCity);
		RebuildCities();
		RefreshSelection();
		SetStatus($"已将「{_selCity.Name}」移到 ({_selCx}, {_selLat})。");
	}

	private void OnCityDelete()
	{
		if (_selCity == null)
			return;

		string name = _selCity.Name;
		_data.Cities.Remove(_selCity);
		_selCity = null;
		RebuildCities();
		RefreshSelection();
		SetStatus($"已删除城池「{name}」。");
	}

	// ---- 控件工厂 ----

	private static Label Title(string text) => new Label { Text = text };

	private static SpinBox MakeSpin(double min, double max, double value) => new SpinBox
	{
		MinValue = min,
		MaxValue = max,
		Step = 1,
		Value = value,
		CustomMinimumSize = new Vector2(140, 0),
	};

	private static HBoxContainer Row(string label, Control control)
	{
		var row = new HBoxContainer();
		row.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(70, 0) });
		control.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
		row.AddChild(control);
		return row;
	}
}
