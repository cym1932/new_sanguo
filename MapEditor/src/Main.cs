using System;
using System.Collections.Generic;
using System.IO;
using Godot;

namespace MapEditor;

/// <summary>
/// 地图编辑器主界面：左侧地图视图，右侧格子信息与工具面板。
/// </summary>
public partial class Main : Control
{
	private MapData _data;
	private MapView _view;

	private OptionButton _toolOption;
	private OptionButton _brushTerrainOption;
	private SpinBox _brushHeightSpin;
	private OptionButton _adminBrushOption;
	private OptionButton _cellCommanderyOption;
	private Label _cellCommanderyLabel;
	private readonly List<CommanderyInfo> _cmdList = new();

	private Label _coordLabel;
	private Label _terrainLabel;
	private Label _heightLabel;
	private Label _nameLabel;
	private Label _cityLabel;

	private OptionButton _terrainEdit;
	private SpinBox _heightEdit;
	private LineEdit _nameEdit;

	private CityInfo _selectedCity;
	private Label _cityEditStatus;
	private Label _cityCommanderyLabel;
	private LineEdit _cityNameEdit;
	private SpinBox _cityLevelSpin;
	private SpinBox _citySizeWSpin;
	private SpinBox _citySizeHSpin;
	private SpinBox _cityXSpin;
	private SpinBox _cityYSpin;
	private SpinBox _cityPop262Spin;
	private SpinBox _cityPop184Spin;
	private CheckBox _cityCapitalCheck;
	private Button _cityApplyBtn;
	private Button _cityDeleteBtn;

	private LineEdit _dataDirEdit;
	private Label _statusLabel;

	private int _selX = -1;
	private int _selY = -1;

	private string _screenshotPath;
	private int _framesUntilShot = -1;

	public override void _Ready()
	{
		CreateTheme();
		BuildUi();
		PathFinder.ConfigPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(
			ProjectSettings.GlobalizePath("res://"), "..", "pathfinding", "path_cost.json"));

		string dir = DefaultDataDir();
		_dataDirEdit.Text = dir;
		LoadMap(dir);

		string[] args = OS.GetCmdlineUserArgs();
		foreach (string arg in args)
		{
			if (arg.StartsWith("--screenshot=", StringComparison.Ordinal))
			{
				_screenshotPath = arg.Substring("--screenshot=".Length);
				_framesUntilShot = 10;
			}
		}
	}

	public override void _Process(double delta)
	{
		if (_framesUntilShot > 0)
		{
			_framesUntilShot--;
			if (_framesUntilShot == 0 && !string.IsNullOrEmpty(_screenshotPath))
			{
				Image img = GetViewport().GetTexture().GetImage();
				Error err = img.SavePng(_screenshotPath);
				GD.Print($"screenshot -> {_screenshotPath} ({err})");
				GetTree().Quit();
			}
		}
	}

	public override void _UnhandledKeyInput(InputEvent @event)
	{
		if (@event is InputEventKey key && key.Pressed && !key.Echo &&
			key.CtrlPressed && key.Keycode == Key.S)
		{
			SaveMap();
			GetViewport().SetInputAsHandled();
			return;
		}

		// 选中城池时，方向键每按一次移动城池 1 格（与 3D 编辑器一致）
		if (@event is InputEventKey arrow && arrow.Pressed && !arrow.Echo && _selectedCity != null)
		{
			int dx = 0;
			int dy = 0;
			if (arrow.Keycode == Key.Left) dx = -1;
			else if (arrow.Keycode == Key.Right) dx = 1;
			else if (arrow.Keycode == Key.Up) dy = 1;    // 北 = 纬度增大
			else if (arrow.Keycode == Key.Down) dy = -1;

			if (dx != 0 || dy != 0)
			{
				MoveSelectedCity(dx, dy);
				GetViewport().SetInputAsHandled();
			}
		}
	}

	// ------------------------------------------------------------
	// 主题（使用系统字体以正常显示中文）
	// ------------------------------------------------------------

	private void CreateTheme()
	{
		var font = new SystemFont
		{
			FontNames = new[]
			{
				"Microsoft YaHei",
				"SimHei",
				"Noto Sans CJK SC",
				"Source Han Sans SC",
				"PingFang SC",
                "sans-serif"
			},
			AllowSystemFallback = true,
		};

		Theme = new Theme
		{
			DefaultFont = font,
			DefaultFontSize = 15,
		};
	}

	// ------------------------------------------------------------
	// 界面搭建
	// ------------------------------------------------------------

	private void BuildUi()
	{
		var root = new VBoxContainer();
		root.SetAnchorsPreset(LayoutPreset.FullRect);
		AddChild(root);

		var content = new HBoxContainer
		{
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			SizeFlagsVertical = SizeFlags.ExpandFill,
		};
		root.AddChild(content);

		// ---- 地图视图 ----
		_view = new MapView
		{
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			SizeFlagsVertical = SizeFlags.ExpandFill,
			CustomMinimumSize = new Vector2(480, 320),
		};
		content.AddChild(_view);
		_view.CellSelected += OnCellSelected;
		_view.CellPainted += OnCellPainted;
		_view.PathStatusChanged += SetStatus;

		// ---- 右侧面板 ----
		var panel = new PanelContainer { CustomMinimumSize = new Vector2(390, 0) };
		content.AddChild(panel);

		var panelMargin = new MarginContainer();
		panelMargin.AddThemeConstantOverride("margin_left", 14);
		panelMargin.AddThemeConstantOverride("margin_right", 14);
		panelMargin.AddThemeConstantOverride("margin_top", 12);
		panelMargin.AddThemeConstantOverride("margin_bottom", 12);
		panel.AddChild(panelMargin);

		var scroll = new ScrollContainer
		{
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
			VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			SizeFlagsVertical = SizeFlags.ExpandFill,
		};
		panelMargin.AddChild(scroll);

		var vbox = new VBoxContainer
		{
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		vbox.AddThemeConstantOverride("separation", 7);
		scroll.AddChild(vbox);

		// 工具
		vbox.AddChild(SectionLabel("■ 工具"));
		_toolOption = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_toolOption.AddItem("拖动 / 查看");
		_toolOption.AddItem("地形画笔");
		_toolOption.AddItem("高度画笔");
		_toolOption.AddItem("行政区划画笔");
		_toolOption.AddItem("寻路测试");
		_toolOption.ItemSelected += OnToolSelected;
		vbox.AddChild(_toolOption);

		vbox.AddChild(InfoLabel(
			"拖动工具：左键拖拽平移，单击选中格子。\n" +
			"画笔工具：左键涂抹，中键/右键拖拽平移。\n" +
			"滚轮缩放；颜色越亮表示高度越高。"));

		var boundaryCheck = new CheckBox { Text = "显示州/郡分界线", ButtonPressed = true };
		boundaryCheck.Toggled += pressed =>
		{
			if (_view == null)
				return;
			_view.ShowBoundaries = pressed;
			_view.QueueRedraw();
		};
		vbox.AddChild(boundaryCheck);

		// 地形画笔
		var brushTerrainRow = new HBoxContainer();
		brushTerrainRow.AddChild(new Label { Text = "地形画笔：" });
		_brushTerrainOption = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_brushTerrainOption.AddItem("平地");
		_brushTerrainOption.AddItem("山地");
		_brushTerrainOption.AddItem("水域");
		_brushTerrainOption.AddItem("海洋");
		_brushTerrainOption.AddItem("高原");
		_brushTerrainOption.AddItem("不可通行");
		_brushTerrainOption.Selected = 2;
		_brushTerrainOption.ItemSelected += OnBrushTerrainSelected;
		brushTerrainRow.AddChild(_brushTerrainOption);
		vbox.AddChild(brushTerrainRow);

		// 高度画笔
		var brushHeightRow = new HBoxContainer();
		brushHeightRow.AddChild(new Label { Text = "高度画笔：" });
		_brushHeightSpin = new SpinBox
		{
			MinValue = 0,
			MaxValue = 10,
			Step = 1,
			Value = 0,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		_brushHeightSpin.ValueChanged += OnBrushHeightChanged;
		brushHeightRow.AddChild(_brushHeightSpin);
		vbox.AddChild(brushHeightRow);

		var adminBrushRow = new HBoxContainer();
		adminBrushRow.AddChild(new Label { Text = "区划画笔郡：" });
		_adminBrushOption = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_adminBrushOption.ItemSelected += OnAdminBrushSelected;
		adminBrushRow.AddChild(_adminBrushOption);
		vbox.AddChild(adminBrushRow);

		vbox.AddChild(new HSeparator());

		// 格子信息
		vbox.AddChild(SectionLabel("■ 当前格子"));
		_coordLabel = InfoLabel("点击地图上的格子查看信息");
		_terrainLabel = InfoLabel("地形：—");
		_heightLabel = InfoLabel("高度：—");
		_nameLabel = InfoLabel("地名：—");
		_cityLabel = InfoLabel("城池：—");
		_cellCommanderyLabel = InfoLabel("所属郡：—");
		vbox.AddChild(_coordLabel);
		vbox.AddChild(_terrainLabel);
		vbox.AddChild(_heightLabel);
		vbox.AddChild(_nameLabel);
		vbox.AddChild(_cityLabel);
		vbox.AddChild(_cellCommanderyLabel);

		vbox.AddChild(new HSeparator());

		// 修改格子
		vbox.AddChild(SectionLabel("■ 修改当前格子"));
		var grid = new GridContainer
		{
			Columns = 2,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		grid.AddThemeConstantOverride("h_separation", 10);
		grid.AddThemeConstantOverride("v_separation", 6);
		vbox.AddChild(grid);

		grid.AddChild(new Label { Text = "地形" });
		_terrainEdit = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_terrainEdit.AddItem("平地");
		_terrainEdit.AddItem("山地");
		_terrainEdit.AddItem("水域");
		_terrainEdit.AddItem("海洋");
		_terrainEdit.AddItem("高原");
		_terrainEdit.AddItem("不可通行");
		grid.AddChild(_terrainEdit);

		grid.AddChild(new Label { Text = "高度" });
		_heightEdit = new SpinBox
		{
			MinValue = 0,
			MaxValue = 10,
			Step = 1,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		grid.AddChild(_heightEdit);

		grid.AddChild(new Label { Text = "地名" });
		_nameEdit = new LineEdit { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		grid.AddChild(_nameEdit);

		grid.AddChild(new Label { Text = "所属郡" });
		_cellCommanderyOption = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		grid.AddChild(_cellCommanderyOption);

		var applyBtn = new Button { Text = "应用修改" };
		applyBtn.Pressed += OnApplyPressed;
		vbox.AddChild(applyBtn);

		vbox.AddChild(new HSeparator());

		// 城池编辑
		vbox.AddChild(SectionLabel("■ 城池编辑"));
		_cityEditStatus = InfoLabel("点击城池格子选择城池");
		vbox.AddChild(_cityEditStatus);
		_cityCommanderyLabel = InfoLabel("所属郡：—");
		vbox.AddChild(_cityCommanderyLabel);

		var cityGrid = new GridContainer
		{
			Columns = 2,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		cityGrid.AddThemeConstantOverride("h_separation", 10);
		cityGrid.AddThemeConstantOverride("v_separation", 6);
		vbox.AddChild(cityGrid);

		cityGrid.AddChild(new Label { Text = "名称" });
		_cityNameEdit = new LineEdit { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		cityGrid.AddChild(_cityNameEdit);

		cityGrid.AddChild(new Label { Text = "等级" });
		_cityLevelSpin = new SpinBox
		{
			MinValue = 1,
			MaxValue = 10,
			Step = 1,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		cityGrid.AddChild(_cityLevelSpin);

		cityGrid.AddChild(new Label { Text = "宽度（格）" });
		_citySizeWSpin = new SpinBox
		{
			MinValue = 1,
			MaxValue = 64,
			Step = 1,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		cityGrid.AddChild(_citySizeWSpin);

		cityGrid.AddChild(new Label { Text = "高度（格）" });
		_citySizeHSpin = new SpinBox
		{
			MinValue = 1,
			MaxValue = 64,
			Step = 1,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		cityGrid.AddChild(_citySizeHSpin);

		cityGrid.AddChild(new Label { Text = "X 位置" });
		_cityXSpin = new SpinBox
		{
			MinValue = 0,
			MaxValue = 499,
			Step = 1,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		cityGrid.AddChild(_cityXSpin);

		cityGrid.AddChild(new Label { Text = "Y 位置" });
		_cityYSpin = new SpinBox
		{
			MinValue = 0,
			MaxValue = 399,
			Step = 1,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		cityGrid.AddChild(_cityYSpin);

		cityGrid.AddChild(new Label { Text = "262 人口" });
		_cityPop262Spin = new SpinBox
		{
			MinValue = 0,
			MaxValue = 100000000,
			Step = 1000,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		cityGrid.AddChild(_cityPop262Spin);

		cityGrid.AddChild(new Label { Text = "184 人口" });
		_cityPop184Spin = new SpinBox
		{
			MinValue = 0,
			MaxValue = 100000000,
			Step = 1000,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		cityGrid.AddChild(_cityPop184Spin);

		cityGrid.AddChild(new Label { Text = "治所" });
		_cityCapitalCheck = new CheckBox();
		cityGrid.AddChild(_cityCapitalCheck);

		var cityApplyRow = new HBoxContainer();
		_cityApplyBtn = new Button { Text = "应用城池修改", SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_cityApplyBtn.Pressed += OnApplyCityPressed;
		cityApplyRow.AddChild(_cityApplyBtn);
		vbox.AddChild(cityApplyRow);

		var cityButtonRow = new HBoxContainer();
		var addCityBtn = new Button { Text = "添加城池", SizeFlagsHorizontal = SizeFlags.ExpandFill };
		addCityBtn.Pressed += OnAddCityPressed;
		_cityDeleteBtn = new Button { Text = "删除城池", SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_cityDeleteBtn.Pressed += OnDeleteCityPressed;
		cityButtonRow.AddChild(addCityBtn);
		cityButtonRow.AddChild(_cityDeleteBtn);
		vbox.AddChild(cityButtonRow);

		vbox.AddChild(new HSeparator());

		// 保存 / 载入
		var saveRow = new HBoxContainer();
		var saveBtn = new Button { Text = "保存到文件", SizeFlagsHorizontal = SizeFlags.ExpandFill };
		saveBtn.Pressed += OnSavePressed;
		var reloadBtn = new Button { Text = "重新载入", SizeFlagsHorizontal = SizeFlags.ExpandFill };
		reloadBtn.Pressed += OnReloadPressed;
		saveRow.AddChild(saveBtn);
		saveRow.AddChild(reloadBtn);
		vbox.AddChild(saveRow);

		vbox.AddChild(new HSeparator());

		// 数据目录
		vbox.AddChild(SectionLabel("■ 数据目录"));
		_dataDirEdit = new LineEdit { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		vbox.AddChild(_dataDirEdit);
		var dirRow = new HBoxContainer();
		var loadBtn = new Button { Text = "载入该目录", SizeFlagsHorizontal = SizeFlags.ExpandFill };
		loadBtn.Pressed += OnLoadPressed;
		dirRow.AddChild(loadBtn);
		vbox.AddChild(dirRow);

		// ---- 底部状态栏 ----
		var statusPanel = new PanelContainer();
		root.AddChild(statusPanel);
		var statusMargin = new MarginContainer();
		statusMargin.AddThemeConstantOverride("margin_left", 10);
		statusMargin.AddThemeConstantOverride("margin_right", 10);
		statusMargin.AddThemeConstantOverride("margin_top", 4);
		statusMargin.AddThemeConstantOverride("margin_bottom", 4);
		statusPanel.AddChild(statusMargin);
		_statusLabel = new Label { Text = "" };
		statusMargin.AddChild(_statusLabel);
	}

	private static Label SectionLabel(string text)
	{
		return new Label { Text = text };
	}

	private static Label InfoLabel(string text)
	{
		return new Label
		{
			Text = text,
			AutowrapMode = TextServer.AutowrapMode.WordSmart,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
	}

	// ------------------------------------------------------------
	// 数据载入 / 保存
	// ------------------------------------------------------------

	private static string DefaultDataDir()
	{
		string projectDir = ProjectSettings.GlobalizePath("res://");
		if (string.IsNullOrEmpty(projectDir))
			projectDir = AppContext.BaseDirectory;

		var candidates = new List<string>
		{
			Path.GetFullPath(Path.Combine(projectDir, "..", "assets")),
			Path.GetFullPath(Path.Combine(projectDir, "..")),
			Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "assets")),
			Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..")),
			projectDir,
			AppContext.BaseDirectory,
		};

		foreach (string c in candidates)
		{
			if (File.Exists(Path.Combine(c, "map_terrain.bin")))
				return c;
		}
		return candidates[0];
	}

	private void LoadMap(string dir)
	{
		try
		{
			_data = MapData.Load(dir);
			_view.SetData(_data);
			_selX = -1;
			_selY = -1;
			_selectedCity = null;

			_cityXSpin.MaxValue = _data.Width - 1;
			_cityYSpin.MaxValue = _data.Height - 1;
			SetCityEditingEnabled(false);
			_cityEditStatus.Text = "点击城池格子选择城池";

			PopulateCommanderies();
			_view.BrushCommanderyId = 0;

			_dataDirEdit.Text = dir;
			_coordLabel.Text = "点击地图上的格子查看信息";
			_terrainLabel.Text = "地形：—";
			_heightLabel.Text = "高度：—";
			_nameLabel.Text = "地名：—";
			_cityLabel.Text = "城池：—";
			_cellCommanderyLabel.Text = "所属郡：—";

			SetStatus($"已载入 {_data.Width}×{_data.Height} 地图（{_data.Cities.Count} 座城池）：{dir}");
		}
		catch (Exception ex)
		{
			SetStatus("载入失败：" + ex.Message);
			GD.PushError(ex.ToString());
		}
	}

	private void PopulateCommanderies()
	{
		_cmdList.Clear();
		_cmdList.Add(null);

		if (_data != null)
		{
			var sorted = new List<CommanderyInfo>(_data.Commanderies);
			sorted.Sort((a, b) => a.Id.CompareTo(b.Id));
			_cmdList.AddRange(sorted);
		}

		foreach (OptionButton option in new[] { _adminBrushOption, _cellCommanderyOption })
		{
			if (option == null)
				continue;
			option.Clear();
			for (int i = 0; i < _cmdList.Count; i++)
				option.AddItem(CommanderyLabel(_cmdList[i]));
			option.Select(0);
		}
	}

	private static string CommanderyLabel(CommanderyInfo cmd)
	{
		return cmd == null ? "（无）" : $"#{cmd.Id} {cmd.Name}（{cmd.Province}）";
	}

	private int CommanderyIndex(ushort id)
	{
		for (int i = 1; i < _cmdList.Count; i++)
		{
			if (_cmdList[i] != null && _cmdList[i].Id == id)
				return i;
		}
		return 0;
	}

	private ushort SelectedCommanderyId(OptionButton option)
	{
		if (option == null)
			return 0;
		int idx = option.Selected;
		return idx > 0 && idx < _cmdList.Count && _cmdList[idx] != null ? _cmdList[idx].Id : (ushort)0;
	}

	private void OnAdminBrushSelected(long index)
	{
		if (_view == null)
			return;
		int i = (int)index;
		_view.BrushCommanderyId = i > 0 && i < _cmdList.Count && _cmdList[i] != null
			? _cmdList[i].Id
			: (ushort)0;
	}

	private void SaveMap()
	{
		if (_data == null)
		{
			SetStatus("没有可保存的地图数据。");
			return;
		}

		try
		{
			string dir = _dataDirEdit.Text;
			_data.Save(dir);
			SetStatus($"已保存地形/高度/地名/城池到：{dir}");
		}
		catch (Exception ex)
		{
			SetStatus("保存失败：" + ex.Message);
			GD.PushError(ex.ToString());
		}
	}

	private void SetStatus(string text)
	{
		if (_statusLabel != null)
			_statusLabel.Text = text;
		GD.Print(text);
	}

	// ------------------------------------------------------------
	// 工具事件
	// ------------------------------------------------------------

	private void OnToolSelected(long index)
	{
		if (_view == null)
			return;
		_view.ClearPath(); // 切换工具即清除寻路显示
		_view.Tool = (MapView.ToolKind)index;

		string tip = index switch
		{
			0 => "工具：拖动 / 查看（左键拖拽平移，单击选格）",
			1 => "工具：地形画笔（左键涂抹当前地形）",
			2 => "工具：高度画笔（左键涂抹当前高度）",
			3 => "工具：行政区划画笔（左键把格子改到所选郡）",
			4 => "工具：寻路测试（先点起点，再点终点）",
			_ => "",
		};
		SetStatus(tip);
	}

	private void OnBrushTerrainSelected(long index)
	{
		if (_view != null)
			_view.BrushTerrain = (byte)index;
	}

	private void OnBrushHeightChanged(double value)
	{
		if (_view != null)
			_view.BrushHeight = (byte)Math.Round(value);
	}

	// ------------------------------------------------------------
	// 格子事件
	// ------------------------------------------------------------

	private void OnCellSelected(int x, int lat)
	{
		if (_data == null)
			return;

		// 点击地图时让输入框失去焦点，方向键才能用于移动城池
		GetViewport().GuiReleaseFocus();

		_selX = x;
		_selY = lat;

		int i = _data.Index(x, lat);
		_coordLabel.Text = $"X={x}, Y={lat}\n经度 {_data.LonOf(x):F3}°E，纬度 {_data.LatOf(lat):F3}°N";

		_terrainEdit.Select(_data.Terrain[i]);
		_heightEdit.Value = _data.Elevation[i];
		_nameEdit.Text = _data.Names[i] ?? "";

		RefreshInfoLabels();
		SelectCity(FindCityAt(x, lat));
	}

	private void OnCellPainted(int x, int lat)
	{
		if (x == _selX && lat == _selY)
			RefreshInfoLabels();
	}

	private void RefreshInfoLabels()
	{
		if (_data == null || _selX < 0 || _selY < 0)
			return;

		int i = _data.Index(_selX, _selY);
		byte terrain = _data.Terrain[i];
		byte height = _data.Elevation[i];

		_terrainLabel.Text = $"地形：{_data.TerrainName(terrain)}（{terrain}）";
		_heightLabel.Text = $"高度：{height} 级";
		_nameLabel.Text = string.IsNullOrEmpty(_data.Names[i])
			? "地名：（空）"
			: $"地名：{_data.Names[i]}";

		CityInfo found = null;
		foreach (CityInfo c in _data.Cities)
		{
			if (c.Contains(_selX, _selY))
			{
				found = c;
				break;
			}
		}

		if (found != null)
		{
			string capital = found.IsCapital ? "，治所" : "";
			_cityLabel.Text =
				$"城池：{found.Name}（{found.Province}·{found.Commandery}{capital}，郡 #{found.CommanderyId}）\n" +
				$"等级 {found.Level}，大小 {found.SizeW}×{found.SizeH}，262年 {found.Pop262:N0} 人，184年 {found.Pop184:N0} 人";
		}
		else
		{
			_cityLabel.Text = "城池：无";
		}

		ushort cellCmd = 0;
		if (_data.CommanderyGrid.Length == _data.Width * _data.Height)
			cellCmd = _data.CommanderyGrid[i];
		CommanderyInfo cellCmdInfo = _data.GetCommandery(cellCmd);
		if (_cellCommanderyLabel != null)
		{
			_cellCommanderyLabel.Text = cellCmdInfo != null
				? $"所属郡：#{cellCmdInfo.Id} {cellCmdInfo.Name}（{cellCmdInfo.Province}）"
				: "所属郡：无";
		}
		if (_cellCommanderyOption != null)
			_cellCommanderyOption.Select(CommanderyIndex(cellCmd));
	}

	// ------------------------------------------------------------
	// 城池编辑
	// ------------------------------------------------------------

	private CityInfo FindCityAt(int x, int lat)
	{
		if (_data == null)
			return null;
		foreach (CityInfo c in _data.Cities)
		{
			if (c.Contains(x, lat))
				return c;
		}
		return null;
	}

	private void SelectCity(CityInfo city)
	{
		_selectedCity = city;
		if (city == null)
		{
			_cityEditStatus.Text = "未选中城池（点击城池所在格子选择）";
			if (_cityCommanderyLabel != null)
				_cityCommanderyLabel.Text = "所属郡：—";
			SetCityEditingEnabled(false);
			return;
		}

		_cityEditStatus.Text =
			$"已选中：{city.Name}（{city.Province}·{city.Commandery}） 中心 ({city.LonIdx}, {city.LatIdx})";
		CommanderyInfo cmd = _data?.GetCommandery(city.CommanderyId);
		if (_cityCommanderyLabel != null)
		{
			_cityCommanderyLabel.Text = cmd != null
				? $"所属郡：#{cmd.Id} {cmd.Name}（{cmd.Province}）"
				: $"所属郡：未分配（#{city.CommanderyId}）";
		}
		SetCityEditingEnabled(true);
		_cityNameEdit.Text = city.Name;
		_cityLevelSpin.Value = city.Level;
		_citySizeWSpin.Value = city.SizeW;
		_citySizeHSpin.Value = city.SizeH;
		_cityXSpin.Value = city.LonIdx;
		_cityYSpin.Value = city.LatIdx;
		_cityPop262Spin.Value = city.Pop262;
		_cityPop184Spin.Value = city.Pop184;
		_cityCapitalCheck.ButtonPressed = city.IsCapital;
	}

	private void SetCityEditingEnabled(bool enabled)
	{
		if (_cityNameEdit == null)
			return;
		_cityNameEdit.Editable = enabled;
		_cityLevelSpin.Editable = enabled;
		_citySizeWSpin.Editable = enabled;
		_citySizeHSpin.Editable = enabled;
		_cityXSpin.Editable = enabled;
		_cityYSpin.Editable = enabled;
		_cityPop262Spin.Editable = enabled;
		_cityPop184Spin.Editable = enabled;
		_cityCapitalCheck.Disabled = !enabled;
		_cityApplyBtn.Disabled = !enabled;
		_cityDeleteBtn.Disabled = !enabled;

		if (!enabled)
		{
			_cityNameEdit.Text = "";
			_cityLevelSpin.Value = 1;
			_citySizeWSpin.Value = 1;
			_citySizeHSpin.Value = 1;
			_cityXSpin.Value = 0;
			_cityYSpin.Value = 0;
			_cityPop262Spin.Value = 0;
			_cityPop184Spin.Value = 0;
			_cityCapitalCheck.ButtonPressed = false;
		}
	}

	private void OnApplyCityPressed()
	{
		if (_data == null || _selectedCity == null)
		{
			SetStatus("请先选择一个城池。");
			return;
		}

		CityInfo city = _selectedCity;
		city.Name = string.IsNullOrWhiteSpace(_cityNameEdit.Text) ? "新城" : _cityNameEdit.Text.Trim();
		city.Level = (byte)Math.Clamp(Math.Round(_cityLevelSpin.Value), 1, 10);
		city.SizeW = (byte)Math.Clamp(Math.Round(_citySizeWSpin.Value), 1, 64);
		city.SizeH = (byte)Math.Clamp(Math.Round(_citySizeHSpin.Value), 1, 64);
		city.LonIdx = (ushort)Math.Clamp(Math.Round(_cityXSpin.Value), 0, _data.Width - 1);
		city.LatIdx = (ushort)Math.Clamp(Math.Round(_cityYSpin.Value), 0, _data.Height - 1);
		city.Pop262 = (uint)Math.Max(0, Math.Round(_cityPop262Spin.Value));
		city.Pop184 = (uint)Math.Max(0, Math.Round(_cityPop184Spin.Value));
		city.IsCapital = _cityCapitalCheck.ButtonPressed;

		_data.AssignNearestCommandery(city);

		SelectCity(city);
		_view.RefreshCities();
		RefreshInfoLabels();
		SetStatus($"已修改城池“{city.Name}”，点击“保存到文件”写回磁盘。");
	}

	/// <summary>方向键移动选中的城池 1 格（立即生效，并重新分配所属郡）。</summary>
	private void MoveSelectedCity(int dx, int dy)
	{
		if (_data == null || _selectedCity == null)
			return;

		int nx = Math.Clamp(_selectedCity.LonIdx + dx, 0, _data.Width - 1);
		int ny = Math.Clamp(_selectedCity.LatIdx + dy, 0, _data.Height - 1);
		if (nx == _selectedCity.LonIdx && ny == _selectedCity.LatIdx)
			return;

		_selectedCity.LonIdx = (ushort)nx;
		_selectedCity.LatIdx = (ushort)ny;
		_data.AssignNearestCommandery(_selectedCity);
		_selX = nx;
		_selY = ny;
		SelectCity(_selectedCity);
		_view.RefreshCities();
		RefreshInfoLabels();
		SetStatus($"城池“{_selectedCity.Name}”移动到 ({nx}, {ny})，点击“保存到文件”写回磁盘。");
	}

	private void OnAddCityPressed()
	{
		if (_data == null)
		{
			SetStatus("尚未载入地图。");
			return;
		}
		if (_selX < 0 || _selY < 0)
		{
			SetStatus("请先点击地图上的目标格子，再添加城池。");
			return;
		}

		CityInfo occupied = FindCityAt(_selX, _selY);
		if (occupied != null)
		{
			SelectCity(occupied);
			SetStatus($"该格已有城池“{occupied.Name}”，已选中它。");
			return;
		}

		var city = new CityInfo
		{
			Name = "新城",
			Province = "",
			Commandery = "",
			IsCapital = false,
			Level = 1,
			SizeW = 1,
			SizeH = 1,
			LonIdx = (ushort)_selX,
			LatIdx = (ushort)_selY,
			Pop262 = 0,
			Pop184 = 0,
		};
		_data.Cities.Add(city);
		_data.AssignNearestCommandery(city);

		SelectCity(city);
		_view.RefreshCities();
		RefreshInfoLabels();
		SetStatus($"已在 ({_selX}, {_selY}) 添加城池“新城”，可修改后点击“保存到文件”。");
	}

	private void OnDeleteCityPressed()
	{
		if (_data == null || _selectedCity == null)
		{
			SetStatus("请先选择一个城池。");
			return;
		}

		string name = _selectedCity.Name;
		_data.Cities.Remove(_selectedCity);
		_selectedCity = null;
		SelectCity(null);
		_view.RefreshCities();
		RefreshInfoLabels();
		SetStatus($"已删除城池“{name}”，点击“保存到文件”写回磁盘。");
	}

	private void OnApplyPressed()
	{
		if (_data == null)
		{
			SetStatus("尚未载入地图。");
			return;
		}
		if (_selX < 0 || _selY < 0)
		{
			SetStatus("请先点击选择一个格子。");
			return;
		}

		int i = _data.Index(_selX, _selY);
		_data.Terrain[i] = (byte)_terrainEdit.Selected;
		_data.Elevation[i] = (byte)Math.Round(_heightEdit.Value);
		_data.Names[i] = _nameEdit.Text ?? "";

		if (_data.CommanderyGrid.Length == _data.Width * _data.Height)
		{
			_data.CommanderyGrid[i] = SelectedCommanderyId(_cellCommanderyOption);
			_view.RefreshBoundaries();
		}

		_view.RefreshCell(_selX, _selY);
		RefreshInfoLabels();
		SetStatus($"已修改格子 ({_selX}, {_selY})，点击“保存到文件”写回磁盘。");
	}

	// ------------------------------------------------------------
	// 按钮事件
	// ------------------------------------------------------------

	private void OnSavePressed()
	{
		SaveMap();
	}

	private void OnReloadPressed()
	{
		LoadMap(_dataDirEdit.Text);
	}

	private void OnLoadPressed()
	{
		LoadMap(_dataDirEdit.Text);
	}
}
