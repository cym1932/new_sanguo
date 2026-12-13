using System;
using System.IO;
using System.Text;
using Godot;

namespace MapEditor3D;

/// <summary>编辑工具。</summary>
public enum ToolMode
{
	Inspect = 0,
	TerrainBrush = 1,
	HeightBrush = 2,
	NewCity = 3,
	PathTest = 4,
}

/// <summary>
/// RTS 风格的 3D 俯视地图编辑器主控制器：相机、输入、拾取、编辑逻辑。
/// 网格/模型构建见 Map3DRoot.Build.cs，界面见 Map3DRoot.Ui.cs。
/// 世界坐标：格子 (cx, row) 覆盖 x∈[cx-W/2, cx+1-W/2]，z∈[row-H/2, row+1-H/2]；
/// 北方在 -Z，南方在 +Z；row = H - 1 - lat。
/// </summary>
public partial class Map3DRoot : Node3D
{
	/// <summary>左键按下后移动超过该像素数才判定为拖拽。</summary>
	private const float DragThresholdPx = 10f;
	/// <summary>左键按住超过该时长后，拖拽才开始平移地图。</summary>
	private const float DragArmSeconds = 0.05f;
	/// <summary>画笔涂抹时的重建间隔（秒），松开鼠标时总会完整重建一次。</summary>
	private const float PaintRebuildSeconds = 0.2f;

	private MapData _data;
	private string _dataDir = "";

	private Node3D _pivot;
	private Camera3D _cam;
	private float _dist = 160f;
	private float _pitchDeg = 55f;
	private float _yawDeg;

	private ToolMode _tool = ToolMode.Inspect;
	private int _terrainValue;
	private int _heightValue = 3;
	/// <summary>正方形画笔的边长（格）。</summary>
	private int _brushSize = 3;
	private bool _rotating;

	// 画笔：按下即开始涂抹，拖动时连续涂抹，不参与点击/拖拽判定
	private bool _painting;
	private bool _dirty;
	private float _rebuildAccum;

	// 普通左键手势：按下 -> (移动超过阈值为拖拽 / 否则为点击或长按)
	private bool _leftDown;
	private bool _leftDragging;
	private float _leftHeld;
	private Vector2 _leftPressPos;
	private Vector2 _leftPending;

	private bool _hasHover;
	private Vector3 _hoverPos;
	private int _hoverCx;
	private int _hoverRow;

	/// <summary>当前选中的格子（_selCx &lt; 0 表示未选中）。选中后左侧信息固定在该格。</summary>
	private CityInfo _selCity;
	private int _selCx = -1;
	private int _selLat = -1;

	// 左侧信息面板当前显示的格子（-2 未初始化，-3 无目标）
	private int _infoCx = -2;
	private int _infoLat = -2;

	public override void _Ready()
	{
		_dataDir = ResolveDataDir();
		PathFinder.ConfigPath = Path.GetFullPath(Path.Combine(
			ProjectSettings.GlobalizePath("res://"), "..", "pathfinding", "path_cost.json"));
		BuildEnvironment();
		BuildCamera();
		BuildWorldNodes();
		BuildUi();
		LoadData();
	}

	public override void _Process(double delta)
	{
		float dt = (float)delta;
		HandleKeyboard(dt);

		if (_leftDown)
		{
			_leftHeld += dt;
			if (_leftDragging && _leftHeld >= DragArmSeconds && _leftPending != Vector2.Zero)
			{
				PanBy(_leftPending);
				_leftPending = Vector2.Zero;
			}
		}

		if (_data == null)
			return;

		UpdateHover();

		// 画笔：按住期间每帧涂抹鼠标所在格子周围的正方形区域
		if (_painting && _hasHover && ApplyBrush(_hoverCx, _hoverRow))
			_dirty = true;

		if (_dirty)
		{
			_rebuildAccum += dt;
			if (!_painting || _rebuildAccum >= PaintRebuildSeconds)
				FlushRebuild();
		}

		UpdateRing();
		UpdateInfoIfChanged();

		bool showLabels = _labelsCheck != null && _labelsCheck.ButtonPressed && _dist < 150f;
		foreach (CityView v in _cityViews)
			v.Label.Visible = showLabels;
	}

	public override void _UnhandledInput(InputEvent e)
	{
		if (e is InputEventMouseButton mb)
		{
			HandleMouseButton(mb);
		}
		else if (e is InputEventMouseMotion mm)
		{
			if (_leftDown)
			{
				if (!_leftDragging && (mm.Position - _leftPressPos).Length() > DragThresholdPx)
				{
					_leftDragging = true;
					ClearSelection(); // 开始拖拽：取消选中
				}
				if (_leftDragging)
					_leftPending += mm.Relative;
			}
			if (_rotating)
			{
				_yawDeg -= mm.Relative.X * 0.3f;
				_pitchDeg = Mathf.Clamp(_pitchDeg + mm.Relative.Y * 0.2f, 22f, 85f);
				UpdateCamera();
			}
		}
		else if (e is InputEventKey ke && ke.Pressed && !ke.Echo)
		{
			// 选中城池且在查看工具下：方向键每按一次移动 1 格（此时方向键不再平移相机）
			if (_data != null && _selCity != null && _tool == ToolMode.Inspect)
			{
				int dx = 0;
				int dy = 0;
				if (ke.Keycode == Key.Left) dx = -1;
				else if (ke.Keycode == Key.Right) dx = 1;
				else if (ke.Keycode == Key.Up) dy = 1;   // 北 = 纬度增大
				else if (ke.Keycode == Key.Down) dy = -1;

				if (dx != 0 || dy != 0)
				{
					MoveSelectedCity(dx, dy);
					GetViewport().SetInputAsHandled();
				}
			}
		}
	}

	// ------------------------------------------------------------
	// 环境 / 相机
	// ------------------------------------------------------------

	private static string ResolveDataDir()
	{
		string projectDir = ProjectSettings.GlobalizePath("res://");
		return Path.GetFullPath(Path.Combine(projectDir, "..", "assets"));
	}

	private void BuildEnvironment()
	{
		// 抗锯齿：减轻地形边缘与斜坡的锯齿和模糊感
		GetViewport().Msaa3D = Viewport.Msaa.Msaa4X;
		GetViewport().ScreenSpaceAA = Viewport.ScreenSpaceAAEnum.Fxaa;

		var env = new WorldEnvironment
		{
			Name = "Environment",
			Environment = new Godot.Environment
			{
				BackgroundMode = Godot.Environment.BGMode.Color,
				BackgroundColor = new Color(0.55f, 0.68f, 0.78f),
				// 环境光压低，使受光面与背光面形成明显反差
				AmbientLightSource = Godot.Environment.AmbientSource.Color,
				AmbientLightColor = new Color(0.62f, 0.68f, 0.78f),
				AmbientLightEnergy = 0.35f,
				// 环境光遮蔽：让山坡凹处与悬崖根部更有立体感
				SsaoEnabled = true,
				SsaoRadius = 1.5f,
				SsaoIntensity = 1.5f,
			},
		};
		AddChild(env);

		// 固定方向的太阳光：从西北方向低角度照射（与相机旋转无关）。
		// 朝向西北的坡面明亮，背向的坡面与投影变暗，高差一目了然。
		var sun = new DirectionalLight3D
		{
			Name = "Sun",
			ShadowEnabled = true,
			LightEnergy = 1.25f,
			LightColor = new Color(1.0f, 0.96f, 0.88f),
			DirectionalShadowMaxDistance = 600f,
			Rotation = new Vector3(Mathf.DegToRad(-38f), Mathf.DegToRad(-145f), 0f),
		};
		AddChild(sun);
	}

	private void BuildCamera()
	{
		_pivot = new Node3D { Name = "CameraPivot" };
		AddChild(_pivot);

		_cam = new Camera3D
		{
			Name = "Camera",
			Fov = 40f,
			Near = 0.5f,
			Far = 3000f,
			Current = true,
		};
		_pivot.AddChild(_cam);
		UpdateCamera();
	}

	private void UpdateCamera()
	{
		_pivot.Rotation = new Vector3(Mathf.DegToRad(-_pitchDeg), Mathf.DegToRad(_yawDeg), 0f);
		_cam.Position = new Vector3(0f, 0f, _dist);
	}

	private Vector3 FlatForward()
	{
		Vector3 f = -_pivot.Basis.Z;
		f.Y = 0f;
		return f.Length() > 1e-4f ? f.Normalized() : Vector3.Forward;
	}

	private Vector3 FlatRight()
	{
		Vector3 r = _pivot.Basis.X;
		r.Y = 0f;
		return r.Length() > 1e-4f ? r.Normalized() : Vector3.Right;
	}

	private void ClampPivot()
	{
		if (_data == null)
			return;
		float hx = _data.Width * 0.5f + 20f;
		float hz = _data.Height * 0.5f + 20f;
		Vector3 p = _pivot.Position;
		p.X = Mathf.Clamp(p.X, -hx, hx);
		p.Z = Mathf.Clamp(p.Z, -hz, hz);
		p.Y = 0f;
		_pivot.Position = p;
	}

	private void PanBy(Vector2 rel)
	{
		float s = _dist * 0.0015f;
		_pivot.Position += (-FlatRight() * rel.X + FlatForward() * rel.Y) * s;
		ClampPivot();
	}

	private void HandleKeyboard(float dt)
	{
		// 选中城池时方向键用于移动城池，因此只用 WASD 平移
		bool arrowsForCity = _selCity != null && _tool == ToolMode.Inspect;

		var dir = Vector2.Zero;
		if (Input.IsKeyPressed(Key.W) || (!arrowsForCity && Input.IsKeyPressed(Key.Up))) dir.Y -= 1f;
		if (Input.IsKeyPressed(Key.S) || (!arrowsForCity && Input.IsKeyPressed(Key.Down))) dir.Y += 1f;
		if (Input.IsKeyPressed(Key.D) || (!arrowsForCity && Input.IsKeyPressed(Key.Right))) dir.X += 1f;
		if (Input.IsKeyPressed(Key.A) || (!arrowsForCity && Input.IsKeyPressed(Key.Left))) dir.X -= 1f;

		if (dir != Vector2.Zero)
		{
			Vector3 mv = FlatRight() * dir.X + FlatForward() * (-dir.Y);
			if (mv.LengthSquared() > 0f)
			{
				_pivot.Position += mv.Normalized() * (_dist * 0.8f * dt);
				ClampPivot();
			}
		}

		if (Input.IsKeyPressed(Key.Q)) { _yawDeg += 90f * dt; UpdateCamera(); }
		if (Input.IsKeyPressed(Key.E)) { _yawDeg -= 90f * dt; UpdateCamera(); }
	}

	private void HandleMouseButton(InputEventMouseButton mb)
	{
		switch (mb.ButtonIndex)
		{
			case MouseButton.WheelUp:
				if (mb.Pressed)
				{
					_dist = Mathf.Max(6f, _dist * 0.88f);
					UpdateCamera();
				}
				break;
			case MouseButton.WheelDown:
				if (mb.Pressed)
				{
					_dist = Mathf.Min(700f, _dist * 1.12f);
					UpdateCamera();
				}
				break;
			case MouseButton.Right:
				// 右键拖动：旋转视角（中键不做任何操作）
				_rotating = mb.Pressed;
				break;
			case MouseButton.Left:
				if (mb.Pressed)
				{
					// 点击地图时让 UI 输入框失去焦点，方向键才能用于移动城池
					GetViewport().GuiReleaseFocus();

					if (IsBrushTool())
					{
						// 画笔：按下即涂抹，不进入点击/拖拽判定
						_painting = true;
						_rebuildAccum = 0f;
						if (_hasHover && ApplyBrush(_hoverCx, _hoverRow))
							_dirty = true;
					}
					else
					{
						_leftDown = true;
						_leftDragging = false;
						_leftHeld = 0f;
						_leftPressPos = mb.Position;
						_leftPending = Vector2.Zero;
					}
				}
				else if (_painting)
				{
					_painting = false;
					FlushRebuild();
				}
				else if (_leftDown)
				{
					bool wasDrag = _leftDragging;
					_leftDown = false;
					_leftDragging = false;
					_leftPending = Vector2.Zero;
					if (!wasDrag)
						OnLeftClick(_leftPressPos); // 点击 / 长按：与点击效果相同
				}
				break;
		}
	}

	private void FlushRebuild()
	{
		if (!_dirty)
			return;
		RebuildTerrain();
		_dirty = false;
		_rebuildAccum = 0f;
	}

	// ------------------------------------------------------------
	// 拾取：沿射线与地表求交（与渲染使用同一份高度数据）
	// ------------------------------------------------------------

	private bool TryPickGround(Vector2 screenPos, out Vector3 hit)
	{
		hit = default;
		if (_cam == null || _data == null)
			return false;

		Vector3 o = _cam.ProjectRayOrigin(screenPos);
		Vector3 d = _cam.ProjectRayNormal(screenPos);
		const float step = 0.25f;
		const float maxT = 4000f;

		float prevT = 0f;
		for (float t = 0f; t <= maxT; t += step)
		{
			Vector3 p = o + d * t;
			float s = SurfaceAt(p.X, p.Z);
			if (float.IsNaN(s))
			{
				prevT = t;
				continue;
			}

			if (p.Y < s)
			{
				// 首次穿过地表：在 [prevT, t] 内二分细化
				float a = prevT;
				float b = t;
				for (int k = 0; k < 14; k++)
				{
					float m = 0.5f * (a + b);
					Vector3 q = o + d * m;
					float sq = SurfaceAt(q.X, q.Z);
					if (float.IsNaN(sq) || q.Y >= sq)
						a = m;
					else
						b = m;
				}

				hit = o + d * b;
				hit.Y = SurfaceAt(hit.X, hit.Z);
				return !float.IsNaN(hit.Y);
			}
			prevT = t;
		}
		return false;
	}

	/// <summary>世界坐标 -> 格子 (cx, row)，已裁剪到地图范围。</summary>
	private void ToCell(Vector3 hit, out int cx, out int row)
	{
		int w = _data.Width;
		int h = _data.Height;
		cx = Math.Clamp(Mathf.FloorToInt(hit.X + w * 0.5f), 0, w - 1);
		row = Math.Clamp(Mathf.FloorToInt(hit.Z + h * 0.5f), 0, h - 1);
	}

	private void UpdateHover()
	{
		_hasHover = TryPickGround(GetViewport().GetMousePosition(), out _hoverPos);
		if (_hasHover)
			ToCell(_hoverPos, out _hoverCx, out _hoverRow);
	}

	private bool IsBrushTool() => _tool == ToolMode.TerrainBrush || _tool == ToolMode.HeightBrush;

	/// <summary>
	/// 正方形画笔覆盖范围的左下角（未裁剪，用于显示）。
	/// (cx, row) 为光标所在格；边长为奇数时光标格居中，偶数时偏向左下。
	/// </summary>
	private void BrushRectRaw(int cx, int row, out int x0, out int r0)
	{
		int ox = (_brushSize - 1) / 2;
		x0 = cx - ox;
		r0 = row - ox;
	}

	// ------------------------------------------------------------
	// 交互
	// ------------------------------------------------------------

	/// <summary>左键点击 / 长按（未拖拽）：对按下位置的格子执行当前工具（画笔已在按下时处理）。</summary>
	private void OnLeftClick(Vector2 screenPos)
	{
		if (_data == null || !TryPickGround(screenPos, out Vector3 hit))
			return;

		ToCell(hit, out int cx, out int row);
		int lat = _data.Height - 1 - row;

		switch (_tool)
		{
			case ToolMode.Inspect:
				// 再次点击同一格：取消选中；否则选中该格（并选中其上的城池）
				if (cx == _selCx && lat == _selLat)
					ClearSelection();
				else
					SelectCell(cx, lat);
				break;
			case ToolMode.NewCity:
				CreateCityAt(cx, lat);
				break;
			case ToolMode.PathTest:
				HandlePathClick(cx, lat);
				break;
		}
	}

	/// <summary>以 (cx, row) 为光标，涂抹边长为 _brushSize 的正方形区域。返回是否有改动。</summary>
	private bool ApplyBrush(int cx, int row)
	{
		if (_data == null)
			return false;

		int w = _data.Width;
		int h = _data.Height;
		BrushRectRaw(cx, row, out int x0, out int r0);
		int x1 = Math.Min(w - 1, x0 + _brushSize - 1);
		int r1 = Math.Min(h - 1, r0 + _brushSize - 1);
		x0 = Math.Max(0, x0);
		r0 = Math.Max(0, r0);

		bool changed = false;
		for (int r = r0; r <= r1; r++)
		{
			for (int x = x0; x <= x1; x++)
			{
				int src = (h - 1 - r) * w + x;
				if (_tool == ToolMode.TerrainBrush)
				{
					byte v = (byte)_terrainValue;
					if (_data.Terrain[src] != v)
					{
						_data.Terrain[src] = v;
						changed = true;
					}
				}
				else
				{
					byte v = (byte)_heightValue;
					if (_data.Elevation[src] != v)
					{
						_data.Elevation[src] = v;
						changed = true;
					}
				}
			}
		}
		return changed;
	}

	private void SelectCell(int cx, int lat)
	{
		_selCx = cx;
		_selLat = lat;
		_selCity = null;
		foreach (CityInfo c in _data.Cities)
		{
			if (c.Contains(cx, lat))
			{
				_selCity = c;
				break;
			}
		}
		RefreshSelection();
	}

	private void ClearSelection()
	{
		if (_selCx < 0 && _selCity == null)
			return;
		_selCx = -1;
		_selLat = -1;
		_selCity = null;
		RefreshSelection();
	}

	/// <summary>方向键移动选中的城池 1 格；选中的格子跟随城池。</summary>
	private void MoveSelectedCity(int dx, int dy)
	{
		if (_data == null || _selCity == null)
			return;

		int nx = Math.Clamp(_selCity.LonIdx + dx, 0, _data.Width - 1);
		int ny = Math.Clamp(_selCity.LatIdx + dy, 0, _data.Height - 1);
		if (nx == _selCity.LonIdx && ny == _selCity.LatIdx)
			return;

		_selCity.LonIdx = (ushort)nx;
		_selCity.LatIdx = (ushort)ny;
		_selCx = nx;
		_selLat = ny;
		_data.AssignNearestCommandery(_selCity);
		RebuildCities();
		RefreshSelection();
		SetStatus($"「{_selCity.Name}」移动到 ({nx}, {ny})。");
	}

	private void CreateCityAt(int cx, int lat)
	{
		var city = new CityInfo
		{
			Name = "新城",
			Level = 3,
			LonIdx = (ushort)cx,
			LatIdx = (ushort)lat,
			SizeW = 2,
			SizeH = 2,
		};
		_data.AssignNearestCommandery(city);
		_data.Cities.Add(city);
		_selCx = cx;
		_selLat = lat;
		_selCity = city;
		RebuildCities();
		RefreshSelection();
		SetStatus($"已在 ({cx}, {lat}) 新建城池，共 {_data.Cities.Count} 座。");
	}

	private void RefreshSelection()
	{
		UpdateSelectionVisual();
		RefreshCityPanel();
		_infoCx = -2; // 强制刷新信息面板
		UpdateInfoIfChanged();
	}

	private void UpdateSelectionVisual()
	{
		if (_data == null || _selCx < 0)
		{
			_selBox.Visible = false;
			return;
		}

		_selBox.Visible = true;
		if (_selCity != null)
		{
			_selBoxMesh.Size = new Vector3(_selCity.SizeW, 0.12f, _selCity.SizeH);
			Vector3 c = FootprintWorldCenter(_selCity.TopLeftX, _selCity.TopLeftY, _selCity.SizeW, _selCity.SizeH);
			_selBox.Position = c + new Vector3(0f, 0.15f, 0f);
		}
		else
		{
			_selBoxMesh.Size = new Vector3(1f, 0.12f, 1f);
			Vector3 c = FootprintWorldCenter(_selCx, _selLat, 1, 1);
			_selBox.Position = c + new Vector3(0f, 0.15f, 0f);
		}
	}

	private void UpdateRing()
	{
		if (_data == null || !_hasHover)
		{
			_ring.Visible = false;
			_brushBox.Visible = false;
			return;
		}

		if (IsBrushTool())
		{
			// 正方形画笔光标：边长 _brushSize
			_ring.Visible = false;
			_brushBox.Visible = true;
			int w = _data.Width;
			int h = _data.Height;
			BrushRectRaw(_hoverCx, _hoverRow, out int x0, out int r0);
			float n = _brushSize;
			_brushBoxMesh.Size = new Vector3(n, 0.08f, n);
			float y = _cellTop[_hoverRow * w + _hoverCx] + 0.08f;
			_brushBox.Position = new Vector3(x0 + n * 0.5f - w * 0.5f, y, r0 + n * 0.5f - h * 0.5f);
			return;
		}

		_brushBox.Visible = false;
		_ring.Visible = true;
		Vector3 c = FootprintWorldCenter(_hoverCx, _data.Height - 1 - _hoverRow, 1, 1);
		_ring.Position = c + new Vector3(0f, 0.1f, 0f);
	}

	// ------------------------------------------------------------
	// 左侧信息面板：未选中时跟随鼠标，选中后固定
	// ------------------------------------------------------------

	private void UpdateInfoIfChanged()
	{
		if (_infoLabel == null || _data == null)
			return;

		int cx;
		int lat;
		if (_selCx >= 0)
		{
			cx = _selCx;
			lat = _selLat;
		}
		else if (_hasHover)
		{
			cx = _hoverCx;
			lat = _data.Height - 1 - _hoverRow;
		}
		else
		{
			cx = -3;
			lat = -3;
		}

		if (cx == _infoCx && lat == _infoLat)
			return;

		_infoCx = cx;
		_infoLat = lat;
		RefreshInfo(cx, lat);
	}

	private void RefreshInfo(int cx, int lat)
	{
		if (cx < 0)
		{
			_infoLabel.Text = "鼠标不在地图上。";
			return;
		}

		int w = _data.Width;
		int idx = lat * w + cx;
		byte t = _data.Terrain[idx];
		byte e = _data.Elevation[idx];
		var sb = new StringBuilder();
		sb.AppendLine(_selCx >= 0 ? $"【已选中】格子 ({cx}, {lat})" : $"格子 ({cx}, {lat})");
		sb.AppendLine($"经纬 {_data.LonOf(cx):F3}°E, {_data.LatOf(lat):F3}°N");
		sb.AppendLine($"地形：{_data.TerrainName(t)}");
		sb.AppendLine(e == 10 ? "高度：高原(10)" : $"高度等级：{e}");
		string name = _data.Names[idx];
		if (!string.IsNullOrEmpty(name))
			sb.AppendLine($"地名：{name}");
		else
			sb.AppendLine("地名：无");
		CommanderyInfo cmd = _data.GetCommandery(_data.CommanderyGrid[idx]);
		sb.AppendLine($"所属郡：{cmd.Province} {cmd.Name}");

		CityInfo city = _selCity;
		if (city == null)
		{
			foreach (CityInfo c in _data.Cities)
			{
				if (c.Contains(cx, lat))
				{
					city = c;
					break;
				}
			}
		}
		if (city != null)
			sb.AppendLine($"城池：{city.Name}（等级 {city.Level}，{city.SizeW}×{city.SizeH}）");

		_infoLabel.Text = sb.ToString();
	}

	// ------------------------------------------------------------
	// 数据
	// ------------------------------------------------------------

	private void LoadData()
	{
		try
		{
			_data = MapData.Load(_dataDir);
		}
		catch (Exception ex)
		{
			SetStatus("加载失败：" + ex.Message);
			GD.PushError(ex.ToString());
			return;
		}

		_selCity = null;
		_selCx = -1;
		_selLat = -1;
		_leftDown = false;
		_leftDragging = false;
		_painting = false;
		_dirty = false;
		ClearPath();

		RebuildTerrain();
		RebuildCities();
		RefreshSelection();
		SetStatus($"已载入 {_data.Width}×{_data.Height}，城池 {_data.Cities.Count} 座。\n数据目录：{_dataDir}");
	}

	private void SaveData()
	{
		if (_data == null)
			return;
		try
		{
			_data.Save(_dataDir);
			SetStatus("已保存到 " + _dataDir);
		}
		catch (Exception ex)
		{
			SetStatus("保存失败：" + ex.Message);
			GD.PushError(ex.ToString());
		}
	}

	private void SetStatus(string msg)
	{
		if (_statusLabel != null)
			_statusLabel.Text = msg;
		GD.Print(msg);
	}
}
