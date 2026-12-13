using System;
using System.Collections.Generic;
using Godot;

namespace MapEditor;

/// <summary>
/// 地图显示控件：负责画布绘制、滚轮缩放、拖拽平移、点击选格与画笔涂改。
/// </summary>
public partial class MapView : Control
{
	public enum ToolKind
	{
		Pan = 0,
		TerrainBrush = 1,
		HeightBrush = 2,
		AdminBrush = 3,
		PathTest = 4
	}

	// 寻路测试：起点、终点与计算结果
	private int _pathSx = -1;
	private int _pathSy = -1;
	private List<(int x, int lat)> _path;
	private float _pathCost;
	private double _pathKm;
	private static readonly Color PathLineColor = new Color(1f, 0.45f, 0.1f);

	public event Action<int, int> CellSelected;
	public event Action<int, int> CellPainted;
	/// <summary>寻路状态文字变化时触发（供状态栏显示）。</summary>
	public event Action<string> PathStatusChanged;

	public ToolKind Tool { get; set; } = ToolKind.Pan;
	public byte BrushTerrain { get; set; } = 2;
	public byte BrushHeight { get; set; } = 0;
	public ushort BrushCommanderyId { get; set; }

	private MapData _data;
	private Image _image;
	private ImageTexture _texture;
	private Font _font;

	private float _zoom = 2f;
	private Vector2 _offset;
	private bool _fitted;

	private bool _panning;
	private Vector2 _panStartLocal;
	private Vector2 _panStartOffset;

	private bool _painting;
	private int _paintLastX = -1;
	private int _paintLastY = -1;

	private int _hoverX = -1;
	private int _hoverY = -1;
	private int _selX = -1;
	private int _selY = -1;

	private ushort[] _cmdGrid;
	private int[] _cmdProvince;
	private ushort[] _coarseCmd;
	private int _coarseW;
	private int _coarseH;
	private bool _boundaryDirty;
	private const int CoarseBlock = 10;

	public bool ShowBoundaries { get; set; } = true;

	public float Zoom => _zoom;
	public int SelectedX => _selX;
	public int SelectedY => _selY;

	public override void _Ready()
	{
		MouseFilter = MouseFilterEnum.Stop;
		ClipContents = true;
		TextureFilter = TextureFilterEnum.Nearest;
		_font = GetThemeDefaultFont();
		Resized += OnResized;
	}

	private void OnResized()
	{
		if (!_fitted)
			FitToView();
	}

	public void SetData(MapData data)
	{
		_data = data;
		_selX = -1;
		_selY = -1;
		_hoverX = -1;
		_hoverY = -1;
		_fitted = false;
		_pathSx = -1;
		_pathSy = -1;
		_path = null;
		_pathError = null;

		_image = Image.CreateEmpty(data.Width, data.Height, false, Image.Format.Rgba8);
		for (int lat = 0; lat < data.Height; lat++)
		{
			int row = data.DisplayRow(lat);
			for (int x = 0; x < data.Width; x++)
			{
				int i = data.Index(x, lat);
				_image.SetPixel(x, row, MapData.ColorFor(data.Terrain[i], data.Elevation[i]));
			}
		}

		_texture = ImageTexture.CreateFromImage(_image);
		BuildBoundaryData(data);
		Callable.From(FitToView).CallDeferred();
		QueueRedraw();
	}

	private void BuildBoundaryData(MapData data)
	{
		_cmdGrid = data.CommanderyGrid;
		_cmdProvince = null;
		_coarseCmd = null;

		if (data.Commanderies.Count == 0 || data.CommanderyGrid.Length != data.Width * data.Height)
			return;

		int maxId = 0;
		foreach (CommanderyInfo cmd in data.Commanderies)
			maxId = Math.Max(maxId, cmd.Id);

		_cmdProvince = new int[maxId + 1];
		var provinceIndex = new Dictionary<string, int>();
		foreach (CommanderyInfo cmd in data.Commanderies)
		{
			if (!provinceIndex.TryGetValue(cmd.Province, out int pi))
			{
				pi = provinceIndex.Count + 1;
				provinceIndex[cmd.Province] = pi;
			}
			if (cmd.Id < _cmdProvince.Length)
				_cmdProvince[cmd.Id] = pi;
		}

		_coarseW = (data.Width + CoarseBlock - 1) / CoarseBlock;
		_coarseH = (data.Height + CoarseBlock - 1) / CoarseBlock;
		_coarseCmd = new ushort[_coarseW * _coarseH];
		BuildCoarseGrid();
	}

	private void BuildCoarseGrid()
	{
		if (_data == null || _coarseCmd == null)
			return;

		ushort[] grid = _data.CommanderyGrid;
		for (int cy = 0; cy < _coarseH; cy++)
		{
			for (int cx = 0; cx < _coarseW; cx++)
			{
				int x0 = cx * CoarseBlock;
				int lat0 = cy * CoarseBlock;
				int x1 = Math.Min(_data.Width, x0 + CoarseBlock);
				int lat1 = Math.Min(_data.Height, lat0 + CoarseBlock);
				int total = (x1 - x0) * (lat1 - lat0);
				if (total <= 0)
					continue;

				var counts = new Dictionary<ushort, int>();
				int nonZero = 0;
				for (int lat = lat0; lat < lat1; lat++)
				{
					for (int x = x0; x < x1; x++)
					{
						ushort id = grid[lat * _data.Width + x];
						if (id == 0)
							continue;
						nonZero++;
						counts.TryGetValue(id, out int n);
						counts[id] = n + 1;
					}
				}

				if (nonZero * 2 < total)
				{
					_coarseCmd[cy * _coarseW + cx] = 0;
					continue;
				}

				ushort bestId = 0;
				int bestCount = -1;
				foreach (KeyValuePair<ushort, int> pair in counts)
				{
					if (pair.Value > bestCount || (pair.Value == bestCount && pair.Key < bestId))
					{
						bestCount = pair.Value;
						bestId = pair.Key;
					}
				}
				_coarseCmd[cy * _coarseW + cx] = bestId;
			}
		}
	}

	/// <summary>刷新单个格子的像素（修改数据后调用）。</summary>
	public void RefreshCell(int x, int lat)
	{
		if (_data == null || _image == null || _texture == null)
			return;
		if (x < 0 || x >= _data.Width || lat < 0 || lat >= _data.Height)
			return;

		int i = _data.Index(x, lat);
		_image.SetPixel(x, _data.DisplayRow(lat), MapData.ColorFor(_data.Terrain[i], _data.Elevation[i]));
		_texture.Update(_image);
		QueueRedraw();
	}

	/// <summary>城池数据变化后重绘城池层。</summary>
	public void RefreshCities()
	{
		QueueRedraw();
	}

	/// <summary>行政区域变化后重建粗边界并重绘。</summary>
	public void RefreshBoundaries()
	{
		_boundaryDirty = true;
		QueueRedraw();
	}

	public void FitToView()
	{
		if (_data == null)
			return;
		Vector2 size = Size;
		if (size.X < 4 || size.Y < 4)
			return;

		_zoom = Mathf.Min(size.X / _data.Width, size.Y / _data.Height) * 0.96f;
		_zoom = Mathf.Clamp(_zoom, 0.3f, 8f);
		_offset = (size - new Vector2(_data.Width, _data.Height) * _zoom) * 0.5f;
		_fitted = true;
		QueueRedraw();
	}

	// ------------------------------------------------------------
	// 输入
	// ------------------------------------------------------------

	public override void _GuiInput(InputEvent @event)
	{
		if (_data == null)
			return;

		if (@event is InputEventMouseButton mb)
		{
			HandleMouseButton(mb);
			AcceptEvent();
		}
		else if (@event is InputEventMouseMotion mm)
		{
			HandleMouseMotion(mm);
			AcceptEvent();
		}
	}

	private void HandleMouseButton(InputEventMouseButton mb)
	{
		Vector2 local = GetLocalMousePosition();
		CellPos cell = CellAt(local);

		if (mb.ButtonIndex == MouseButton.WheelUp && mb.Pressed)
		{
			ZoomAt(local, 1.15f);
			return;
		}
		if (mb.ButtonIndex == MouseButton.WheelDown && mb.Pressed)
		{
			ZoomAt(local, 1f / 1.15f);
			return;
		}

		if (mb.ButtonIndex == MouseButton.Left)
		{
			if (mb.Pressed)
			{
				if (Tool == ToolKind.PathTest)
				{
					if (cell.Ok)
						PathClick(cell.X, cell.Y);
					return;
				}
				if (Tool == ToolKind.Pan)
				{
					BeginPan(local);
					if (cell.Ok)
						SelectCell(cell.X, cell.Y);
				}
				else if (cell.Ok)
				{
					_painting = true;
					_paintLastX = -1;
					_paintLastY = -1;
					PaintAt(cell.X, cell.Y);
				}
				else
				{
					BeginPan(local);
				}
			}
			else
			{
				EndPan();
				_painting = false;
				_paintLastX = -1;
				_paintLastY = -1;
			}
			return;
		}

		if (mb.ButtonIndex == MouseButton.Middle || mb.ButtonIndex == MouseButton.Right)
		{
			if (mb.Pressed)
				BeginPan(local);
			else
				EndPan();
		}
	}

	private void HandleMouseMotion(InputEventMouseMotion mm)
	{
		Vector2 local = GetLocalMousePosition();

		if (_panning)
		{
			if (!Input.IsMouseButtonPressed(MouseButton.Left) &&
				!Input.IsMouseButtonPressed(MouseButton.Middle) &&
				!Input.IsMouseButtonPressed(MouseButton.Right))
			{
				EndPan();
			}
			else
			{
				_offset = _panStartOffset + (local - _panStartLocal);
				QueueRedraw();
				return;
			}
		}

		CellPos cell = CellAt(local);
		if (cell.Ok)
		{
			_hoverX = cell.X;
			_hoverY = cell.Y;
		}
		else
		{
			_hoverX = -1;
			_hoverY = -1;
		}

		if (_painting)
		{
			if (!Input.IsMouseButtonPressed(MouseButton.Left))
			{
				_painting = false;
				_paintLastX = -1;
				_paintLastY = -1;
			}
			else if (cell.Ok)
			{
				if (_paintLastX < 0)
					PaintAt(cell.X, cell.Y);
				else
					PaintLine(_paintLastX, _paintLastY, cell.X, cell.Y);
			}
		}

		QueueRedraw();
	}

	// ------------------------------------------------------------
	// 平移 / 缩放
	// ------------------------------------------------------------

	private void BeginPan(Vector2 local)
	{
		_panning = true;
		_panStartLocal = local;
		_panStartOffset = _offset;
	}

	private void EndPan()
	{
		_panning = false;
	}

	private void ZoomAt(Vector2 pivot, float factor)
	{
		float newZoom = Mathf.Clamp(_zoom * factor, 0.3f, 48f);
		if (Mathf.IsEqualApprox(newZoom, _zoom))
			return;
		_offset = pivot - (pivot - _offset) * (newZoom / _zoom);
		_zoom = newZoom;
		QueueRedraw();
	}

	private readonly struct CellPos
	{
		public readonly bool Ok;
		public readonly int X;
		public readonly int Y;

		public CellPos(bool ok, int x, int y)
		{
			Ok = ok;
			X = x;
			Y = y;
		}
	}

	private CellPos CellAt(Vector2 local)
	{
		if (_data == null)
			return new CellPos(false, 0, 0);

		float fx = (local.X - _offset.X) / _zoom;
		float fy = (local.Y - _offset.Y) / _zoom;
		int x = Mathf.FloorToInt(fx);
		int rowFromTop = Mathf.FloorToInt(fy);
		int lat = _data.Height - 1 - rowFromTop;

		bool ok = x >= 0 && x < _data.Width && lat >= 0 && lat < _data.Height;
		return new CellPos(ok, x, lat);
	}

	private void SelectCell(int x, int lat)
	{
		_selX = x;
		_selY = lat;
		QueueRedraw();
		CellSelected?.Invoke(x, lat);
	}

	// ------------------------------------------------------------
	// 画笔
	// ------------------------------------------------------------

	private void PaintAt(int x, int lat)
	{
		ApplyBrush(x, lat);
		_paintLastX = x;
		_paintLastY = lat;

		_texture.Update(_image);
		QueueRedraw();
		CellPainted?.Invoke(x, lat);
	}

	private void PaintLine(int x0, int y0, int x1, int y1)
	{
		int dx = Math.Abs(x1 - x0);
		int sx = x0 < x1 ? 1 : -1;
		int dy = -Math.Abs(y1 - y0);
		int sy = y0 < y1 ? 1 : -1;
		int err = dx + dy;

		while (true)
		{
			ApplyBrush(x0, y0);
			if (x0 == x1 && y0 == y1)
				break;

			int e2 = 2 * err;
			if (e2 >= dy)
			{
				err += dy;
				x0 += sx;
			}
			if (e2 <= dx)
			{
				err += dx;
				y0 += sy;
			}
		}

		_paintLastX = x1;
		_paintLastY = y1;
		_texture.Update(_image);
		QueueRedraw();
		CellPainted?.Invoke(x1, y1);
	}

	private void ApplyBrush(int x, int lat)
	{
		if (_data == null || _image == null)
			return;
		if (x < 0 || x >= _data.Width || lat < 0 || lat >= _data.Height)
			return;

		int i = _data.Index(x, lat);
		if (Tool == ToolKind.TerrainBrush)
			_data.Terrain[i] = BrushTerrain;
		else if (Tool == ToolKind.HeightBrush)
			_data.Elevation[i] = BrushHeight;
		else if (Tool == ToolKind.AdminBrush)
		{
			if (_data.CommanderyGrid.Length == _data.Width * _data.Height)
			{
				byte t = _data.Terrain[i];
				if (t != 3 && t != 5) // 只修改可通行陆地
				{
					_data.CommanderyGrid[i] = BrushCommanderyId;
					_boundaryDirty = true;
				}
			}
		}

		_image.SetPixel(x, _data.DisplayRow(lat), MapData.ColorFor(_data.Terrain[i], _data.Elevation[i]));
	}

	// ------------------------------------------------------------
	// 绘制
	// ------------------------------------------------------------

	public override void _Draw()
	{
		if (_data == null || _texture == null)
		{
			DrawRect(new Rect2(Vector2.Zero, Size), new Color(0.12f, 0.12f, 0.14f));
			return;
		}

		var mapSize = new Vector2(_data.Width, _data.Height);
		var mapRect = new Rect2(_offset, mapSize * _zoom);

		// 背景
		DrawRect(new Rect2(Vector2.Zero, Size), new Color(0.08f, 0.09f, 0.11f));

		DrawTextureRect(_texture, mapRect, false);
		DrawGrid();
		if (_boundaryDirty)
		{
			BuildCoarseGrid();
			_boundaryDirty = false;
		}
		if (ShowBoundaries)
			DrawBoundaries();
		DrawCities();
		DrawSelection();
		DrawPath();
		DrawMapBorder(mapRect);
	}

	// ------------------------------------------------------------
	// 寻路测试
	// ------------------------------------------------------------

	/// <summary>寻路测试：第一次点击为起点，第二次为终点并计算；路线显示时再次点击清除。</summary>
	private void PathClick(int x, int lat)
	{
		if (_path != null)
		{
			ClearPath();
			return;
		}

		if (_pathSx < 0)
		{
			_pathSx = x;
			_pathSy = lat;
			QueueRedraw();
			PathStatusChanged?.Invoke(PathStatusText());
			return;
		}

		if (!PathFinder.Find(_data, _pathSx, _pathSy, x, lat, out var path, out float cost, out string error))
		{
			_pathError = error;
			QueueRedraw();
			PathStatusChanged?.Invoke(PathStatusText());
			return;
		}

		_pathError = null;
		_path = path;
		_pathCost = cost;
		_pathKm = PathFinder.LengthKm(_data, path);
		QueueRedraw();
		PathStatusChanged?.Invoke(PathStatusText());
	}

	private string _pathError;

	/// <summary>清除寻路的起点、终点、路线与标注。</summary>
	public void ClearPath()
	{
		_pathSx = -1;
		_pathSy = -1;
		_path = null;
		_pathError = null;
		QueueRedraw();
		PathStatusChanged?.Invoke(PathStatusText());
	}

	/// <summary>当前寻路的提示文字（供状态栏显示）。</summary>
	public string PathStatusText()
	{
		if (_pathError != null)
			return "寻路失败：" + _pathError;
		if (_path != null)
			return $"寻路完成：总长度 {_pathKm:F0} 公里，总代价 {_pathCost:F1}。再次点击清除。";
		if (_pathSx >= 0)
			return $"已选定起点 ({_pathSx}, {_pathSy})，请点击终点。";
		return "寻路测试：先点起点，再点终点。";
	}

	private Vector2 CellCenterPx(int x, int lat)
	{
		int row = _data.DisplayRow(lat);
		return new Vector2(_offset.X + (x + 0.5f) * _zoom, _offset.Y + (row + 0.5f) * _zoom);
	}

	private void DrawPath()
	{
		if (_data == null)
			return;

		float r = Mathf.Clamp(_zoom * 0.5f, 3f, 14f);
		if (_pathSx >= 0)
			DrawCircle(CellCenterPx(_pathSx, _pathSy), r, new Color(0.3f, 1f, 0.3f));

		if (_path == null)
			return;

		var pts = new Vector2[_path.Count];
		for (int i = 0; i < _path.Count; i++)
			pts[i] = CellCenterPx(_path[i].x, _path[i].lat);

		if (pts.Length >= 2)
			DrawPolyline(pts, PathLineColor, Mathf.Clamp(_zoom * 0.45f, 2f, 8f), true);

		DrawCircle(pts[pts.Length - 1], r, new Color(1f, 0.25f, 0.25f));

		// 在路线中点标注总长度与总代价
		Vector2 mid = pts[pts.Length / 2];
		string l1 = $"总长度 {_pathKm:F0} 公里";
		string l2 = $"总代价 {_pathCost:F1}";
		float w = Mathf.Max(_font.GetStringSize(l1, HorizontalAlignment.Left, -1, 16).X,
			_font.GetStringSize(l2, HorizontalAlignment.Left, -1, 16).X) + 12f;
		var box = new Rect2(mid + new Vector2(10f, -40f), new Vector2(w, 42f));
		DrawRect(box, new Color(0f, 0f, 0f, 0.7f));
		DrawString(_font, box.Position + new Vector2(6f, 17f), l1, HorizontalAlignment.Left, -1, 16, Colors.White);
		DrawString(_font, box.Position + new Vector2(6f, 36f), l2, HorizontalAlignment.Left, -1, 16, PathLineColor);
	}

	private void DrawMapBorder(Rect2 rect)
	{
		DrawRect(rect, new Color(0.9f, 0.9f, 0.95f, 0.55f), false, 1.5f);
	}

	private void DrawGrid()
	{
		int step = _zoom >= 16f ? 1 : _zoom >= 6f ? 5 : _zoom >= 2f ? 10 : 25;
		var lineColor = new Color(0f, 0f, 0f, 0.16f);
		float w = _data.Width;
		float h = _data.Height;

		for (int x = 0; x <= _data.Width; x += step)
		{
			float px = _offset.X + x * _zoom;
			DrawLine(new Vector2(px, _offset.Y), new Vector2(px, _offset.Y + h * _zoom), lineColor, 1f);
		}
		for (int lat = 0; lat <= _data.Height; lat += step)
		{
			float py = _offset.Y + (_data.Height - lat) * _zoom;
			DrawLine(new Vector2(_offset.X, py), new Vector2(_offset.X + w * _zoom, py), lineColor, 1f);
		}
	}

	private static readonly Color CommanderyLineColor = new Color(0.35f, 0.95f, 1f, 0.55f);
	private static readonly Color ProvinceLineColor = new Color(1f, 0.8f, 0.2f, 0.85f);

	private void DrawBoundaries()
	{
		if (_cmdGrid == null || _cmdGrid.Length != _data.Width * _data.Height)
			return;

		if (_zoom >= 6f)
			DrawBoundariesPrecise();
		else if (_coarseCmd != null)
			DrawBoundariesCoarse();
	}

	private void DrawBoundariesPrecise()
	{
		int w = _data.Width;
		int h = _data.Height;

		int x0 = Math.Max(0, Mathf.FloorToInt((0f - _offset.X) / _zoom));
		int x1 = Math.Min(w - 1, Mathf.FloorToInt((Size.X - _offset.X) / _zoom));
		int rowTop = Math.Max(0, Mathf.FloorToInt((0f - _offset.Y) / _zoom));
		int rowBottom = Math.Min(h - 1, Mathf.FloorToInt((Size.Y - _offset.Y) / _zoom));
		int latMin = h - 1 - rowBottom;
		int latMax = h - 1 - rowTop;

		for (int lat = latMin; lat <= latMax; lat++)
		{
			int row = h - 1 - lat;
			float top = _offset.Y + row * _zoom;
			for (int x = x0; x <= x1; x++)
			{
				ushort id = _cmdGrid[lat * w + x];
				if (id == 0)
					continue;

				if (x + 1 < w)
				{
					ushort idb = _cmdGrid[lat * w + x + 1];
					if (idb != 0 && idb != id)
					{
						bool prov = ProvinceDiffers(id, idb);
						float px = _offset.X + (x + 1) * _zoom;
						DrawLine(new Vector2(px, top), new Vector2(px, top + _zoom),
							prov ? ProvinceLineColor : CommanderyLineColor,
							prov ? 2f : 1f);
					}
				}

				if (lat + 1 < h)
				{
					ushort idb = _cmdGrid[(lat + 1) * w + x];
					if (idb != 0 && idb != id)
					{
						bool prov = ProvinceDiffers(id, idb);
						DrawLine(new Vector2(_offset.X + x * _zoom, top),
							new Vector2(_offset.X + (x + 1) * _zoom, top),
							prov ? ProvinceLineColor : CommanderyLineColor,
							prov ? 2f : 1f);
					}
				}
			}
		}
	}

	private void DrawBoundariesCoarse()
	{
		int block = CoarseBlock;
		int cw = _coarseW;
		int ch = _coarseH;
		float step = block * _zoom;

		int cx0 = Math.Max(0, Mathf.FloorToInt((0f - _offset.X) / step));
		int cx1 = Math.Min(cw - 1, Mathf.FloorToInt((Size.X - _offset.X) / step));

		// Coarse blocks are indexed south -> north, while screen rows grow
		// downward, so the visible block range must be derived from rows.
		float row0 = (0f - _offset.Y) / _zoom;
		float row1 = (Size.Y - _offset.Y) / _zoom;
		int cy0 = Math.Max(0, Mathf.FloorToInt((_data.Height - row1) / block) - 1);
		int cy1 = Math.Min(ch - 1, Mathf.FloorToInt((_data.Height - 1 - row0) / block));

		for (int cy = cy0; cy <= cy1; cy++)
		{
			for (int cx = cx0; cx <= cx1; cx++)
			{
				ushort id = _coarseCmd[cy * cw + cx];
				if (id == 0)
					continue;

				float top = _offset.Y + (_data.Height - (cy + 1) * block) * _zoom;
				float bottom = _offset.Y + (_data.Height - cy * block) * _zoom;

				if (cx + 1 < cw)
				{
					ushort idb = _coarseCmd[cy * cw + cx + 1];
					if (idb != 0 && idb != id)
					{
						bool prov = ProvinceDiffers(id, idb);
						float px = _offset.X + (cx + 1) * step;
						DrawLine(new Vector2(px, top), new Vector2(px, bottom),
							prov ? ProvinceLineColor : CommanderyLineColor,
							prov ? 2.2f : 1.4f);
					}
				}

				if (cy + 1 < ch)
				{
					ushort idb = _coarseCmd[(cy + 1) * cw + cx];
					if (idb != 0 && idb != id)
					{
						bool prov = ProvinceDiffers(id, idb);
						float y = _offset.Y + (_data.Height - (cy + 1) * block) * _zoom;
						DrawLine(new Vector2(_offset.X + cx * step, y),
							new Vector2(_offset.X + (cx + 1) * step, y),
							prov ? ProvinceLineColor : CommanderyLineColor,
							prov ? 2.2f : 1.4f);
					}
				}
			}
		}
	}

	private bool ProvinceDiffers(ushort a, ushort b)
	{
		if (_cmdProvince == null || a >= _cmdProvince.Length || b >= _cmdProvince.Length)
			return false;
		return _cmdProvince[a] != _cmdProvince[b];
	}

	private void DrawCities()
	{
		int fontSize = Mathf.Clamp((int)(_zoom * 0.9f), 10, 20);

		foreach (CityInfo city in _data.Cities)
		{
			int x0 = Math.Max(0, city.TopLeftX);
			int x1 = Math.Min(_data.Width, city.TopLeftX + city.SizeW);
			int lat0 = Math.Max(0, city.TopLeftY);
			int lat1 = Math.Min(_data.Height, city.TopLeftY + city.SizeH);
			if (x1 <= x0 || lat1 <= lat0)
				continue;

			int topRow = _data.DisplayRow(lat1 - 1);
			int bottomRow = _data.DisplayRow(lat0);
			var rect = new Rect2(
				_offset + new Vector2(x0 * _zoom, topRow * _zoom),
				new Vector2((x1 - x0) * _zoom, (bottomRow - topRow + 1) * _zoom));

			DrawRect(rect, new Color(0.9f, 0.12f, 0.12f, 0.45f), true);
			Color border = city.IsCapital ? new Color(1f, 0.85f, 0.2f) : new Color(1f, 0.25f, 0.25f);
			DrawRect(rect, border, false, Mathf.Max(1f, _zoom * 0.12f));

			if (_zoom >= 7f && _font != null)
			{
				Vector2 pos = rect.Position + new Vector2(2f, fontSize);
				DrawString(_font, pos, city.Name, HorizontalAlignment.Left, -1, fontSize,
					new Color(1f, 1f, 1f, 0.95f));
			}
		}
	}

	private void DrawSelection()
	{
		if (_selX >= 0 && _selY >= 0)
		{
			int row = _data.DisplayRow(_selY);
			var rect = new Rect2(
				_offset + new Vector2(_selX * _zoom, row * _zoom),
				new Vector2(_zoom, _zoom));
			DrawRect(rect, new Color(1f, 0.95f, 0.1f, 0.95f), false, Mathf.Max(2f, _zoom * 0.15f));
		}

		if (_hoverX >= 0 && _hoverY >= 0 && (_hoverX != _selX || _hoverY != _selY))
		{
			int row = _data.DisplayRow(_hoverY);
			var rect = new Rect2(
				_offset + new Vector2(_hoverX * _zoom, row * _zoom),
				new Vector2(_zoom, _zoom));
			DrawRect(rect, new Color(1f, 1f, 1f, 0.55f), false, 1f);
		}
	}
}
