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
}

/// <summary>
/// RTS 风格的 3D 俯视地图编辑器主控制器：相机、输入、编辑逻辑。
/// 网格/模型构建见 Map3DRoot.Build.cs，界面见 Map3DRoot.Ui.cs。
/// 世界坐标：格子 (cx, row) 的角点坐标为 (gx - W/2, height, row - H/2)，
/// 北方在 -Z，南方在 +Z；row = H - 1 - lat。
/// </summary>
public partial class Map3DRoot : Node3D
{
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
	private int _brushRadius = 3;
	private bool _painting;
	private bool _panning;
	private bool _rotating;
	private bool _dirty;
	private float _rebuildAccum;

	private bool _hasHover;
	private Vector3 _hoverPos;
	private int _hoverCx;
	private int _hoverRow;

	private CityInfo _selCity;
	private int _selCx = -1;
	private int _selLat = -1;

	public override void _Ready()
	{
		_dataDir = ResolveDataDir();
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

		if (_data == null)
			return;

		UpdateHover();

		if (_painting && IsBrushTool() && _hasHover)
			ApplyBrush(_hoverPos);

		if (_dirty)
		{
			_rebuildAccum += dt;
			if (!_painting || _rebuildAccum >= 0.25f)
			{
				RebuildTerrain();
				_dirty = false;
				_rebuildAccum = 0f;
			}
		}

		UpdateRing();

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
			if (_panning)
				PanBy(mm.Relative);
			if (_rotating)
			{
				_yawDeg -= mm.Relative.X * 0.3f;
				_pitchDeg = Mathf.Clamp(_pitchDeg + mm.Relative.Y * 0.2f, 22f, 85f);
				UpdateCamera();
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
		var env = new WorldEnvironment
		{
			Name = "Environment",
			Environment = new Godot.Environment
			{
				BackgroundMode = Godot.Environment.BGMode.Color,
				BackgroundColor = new Color(0.55f, 0.68f, 0.78f),
				AmbientLightSource = Godot.Environment.AmbientSource.Color,
				AmbientLightColor = new Color(0.65f, 0.66f, 0.70f),
				AmbientLightEnergy = 0.8f,
			},
		};
		AddChild(env);

		var sun = new DirectionalLight3D
		{
			Name = "Sun",
			ShadowEnabled = true,
			LightEnergy = 1.1f,
			Rotation = new Vector3(Mathf.DegToRad(-58f), Mathf.DegToRad(-35f), 0f),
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
		var dir = Vector2.Zero;
		if (Input.IsKeyPressed(Key.W) || Input.IsKeyPressed(Key.Up)) dir.Y -= 1f;
		if (Input.IsKeyPressed(Key.S) || Input.IsKeyPressed(Key.Down)) dir.Y += 1f;
		if (Input.IsKeyPressed(Key.D) || Input.IsKeyPressed(Key.Right)) dir.X += 1f;
		if (Input.IsKeyPressed(Key.A) || Input.IsKeyPressed(Key.Left)) dir.X -= 1f;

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
				_panning = mb.Pressed;
				break;
			case MouseButton.Middle:
				_rotating = mb.Pressed;
				break;
			case MouseButton.Left:
				if (mb.Pressed)
					OnLeftPressed(mb.Position);
				else
					OnLeftReleased();
				break;
		}
	}

	// ------------------------------------------------------------
	// 拾取
	// ------------------------------------------------------------

	private bool TryPickGround(Vector2 screenPos, out Vector3 hit)
	{
		hit = default;
		if (_cam == null)
			return false;

		Vector3 from = _cam.ProjectRayOrigin(screenPos);
		Vector3 dir = _cam.ProjectRayNormal(screenPos);
		Vector3 to = from + dir * 3000f;
		PhysicsRayQueryParameters3D query = PhysicsRayQueryParameters3D.Create(from, to);
		var result = GetWorld3D().DirectSpaceState.IntersectRay(query);
		if (result.Count == 0 || !result.ContainsKey("position"))
			return false;

		hit = (Vector3)result["position"];
		return true;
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

	// ------------------------------------------------------------
	// 交互
	// ------------------------------------------------------------

	private void OnLeftPressed(Vector2 screenPos)
	{
		if (_data == null || !TryPickGround(screenPos, out Vector3 hit))
			return;

		ToCell(hit, out int cx, out int row);
		int lat = _data.Height - 1 - row;

		switch (_tool)
		{
			case ToolMode.Inspect:
				SelectCell(cx, lat);
				break;
			case ToolMode.TerrainBrush:
			case ToolMode.HeightBrush:
				_painting = true;
				ApplyBrush(hit);
				break;
			case ToolMode.NewCity:
				CreateCityAt(cx, lat);
				break;
		}
	}

	private void OnLeftReleased()
	{
		_painting = false;
		if (_dirty)
		{
			RebuildTerrain();
			_dirty = false;
			_rebuildAccum = 0f;
		}
	}

	private void ApplyBrush(Vector3 hit)
	{
		if (_data == null)
			return;

		int w = _data.Width;
		int h = _data.Height;
		float r = _brushRadius;
		float hx = hit.X + w * 0.5f;
		float hz = hit.Z + h * 0.5f;

		int x0 = Math.Max(0, (int)Mathf.Floor(hx - r - 1f));
		int x1 = Math.Min(w - 1, (int)Mathf.Ceil(hx + r));
		int r0 = Math.Max(0, (int)Mathf.Floor(hz - r - 1f));
		int r1 = Math.Min(h - 1, (int)Mathf.Ceil(hz + r));

		bool changed = false;
		for (int row = r0; row <= r1; row++)
		{
			for (int cx = x0; cx <= x1; cx++)
			{
				float dx = cx + 0.5f - hx;
				float dz = row + 0.5f - hz;
				if (dx * dx + dz * dz > r * r)
					continue;

				int src = (h - 1 - row) * w + cx;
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

		if (changed)
			_dirty = true;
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
		RefreshInfo();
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
			return;
		}

		bool brush = IsBrushTool();
		float r = brush ? _brushRadius : 0.5f;
		_ring.Visible = true;

		if (brush)
		{
			_ring.Position = _hoverPos + new Vector3(0f, 0.1f, 0f);
		}
		else
		{
			Vector3 c = FootprintWorldCenter(_hoverCx, _data.Height - 1 - _hoverRow, 1, 1);
			_ring.Position = c + new Vector3(0f, 0.1f, 0f);
		}

		if (!Mathf.IsEqualApprox(_ringRadiusShown, r))
		{
			_ringMesh.TopRadius = r;
			_ringMesh.BottomRadius = r;
			_ringRadiusShown = r;
		}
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
		_painting = false;
		_dirty = false;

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

	private void RefreshInfo()
	{
		if (_infoLabel == null)
			return;

		if (_data == null || _selCx < 0)
		{
			_infoLabel.Text = "未选中格子。";
			return;
		}

		int w = _data.Width;
		int idx = _selLat * w + _selCx;
		byte t = _data.Terrain[idx];
		byte e = _data.Elevation[idx];
		var sb = new StringBuilder();
		sb.AppendLine($"格子 ({_selCx}, {_selLat})");
		sb.AppendLine($"经纬 {_data.LonOf(_selCx):F3}°E, {_data.LatOf(_selLat):F3}°N");
		sb.AppendLine($"地形：{_data.TerrainName(t)}");
		sb.AppendLine(e == 10 ? "高度：高原(10)" : $"高度等级：{e}");
		string name = _data.Names[idx];
		if (!string.IsNullOrEmpty(name))
			sb.AppendLine($"地名：{name}");
		CommanderyInfo cmd = _data.GetCommandery(_data.CommanderyGrid[idx]);
		if (cmd != null)
			sb.AppendLine($"所属郡：{cmd.Province} {cmd.Name}");
		if (_selCity != null)
			sb.AppendLine($"城池：{_selCity.Name}（等级 {_selCity.Level}，{_selCity.SizeW}×{_selCity.SizeH}）");
		_infoLabel.Text = sb.ToString();
	}
}
