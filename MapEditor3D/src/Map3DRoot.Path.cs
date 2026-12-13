using System;
using System.Collections.Generic;
using Godot;

namespace MapEditor3D;

/// <summary>
/// 寻路测试工具：点击起点、再点击终点，计算代价最小路线并沿地表绘制，标注总长度与总代价。
/// 显示中再次点击，或切换到其他工具，即清除寻路显示。
/// </summary>
public partial class Map3DRoot
{
	private const float PathLift = 0.3f;
	private const float PathHalfWidth = 0.14f;

	private int _pathSx = -1;
	private int _pathSy = -1;
	private List<(int x, int lat)> _path;
	private float _pathCost;
	private double _pathKm;

	private MeshInstance3D _pathMi;
	private MeshInstance3D _pathStartMi;
	private MeshInstance3D _pathEndMi;
	private Label3D _pathLabel;
	private SphereMesh _pathMarkerMesh;

	private void BuildPathNodes()
	{
		var lineMat = new StandardMaterial3D
		{
			AlbedoColor = new Color(1f, 0.45f, 0.1f),
			ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
			CullMode = BaseMaterial3D.CullModeEnum.Disabled,
		};
		_pathMarkerMesh = new SphereMesh { Radius = 0.5f, Height = 1.0f, RadialSegments = 12, Rings = 6 };

		_pathMi = new MeshInstance3D
		{
			Name = "PathLine",
			MaterialOverride = lineMat,
			CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
			Visible = false,
		};
		_pathStartMi = MakeMarker("PathStart", new Color(0.3f, 1f, 0.3f));
		_pathEndMi = MakeMarker("PathEnd", new Color(1f, 0.25f, 0.25f));

		_pathLabel = new Label3D
		{
			Name = "PathLabel",
			FontSize = 48,
			PixelSize = 0.04f,
			Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
			NoDepthTest = true,
			OutlineSize = 10,
			OutlineModulate = new Color(0f, 0f, 0f, 0.9f),
			Modulate = new Color(1f, 1f, 1f),
			Visible = false,
		};

		AddChild(_pathMi);
		AddChild(_pathLabel);
	}

	private MeshInstance3D MakeMarker(string name, Color color)
	{
		var mat = new StandardMaterial3D
		{
			AlbedoColor = color,
			ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
		};
		var mi = new MeshInstance3D
		{
			Name = name,
			Mesh = _pathMarkerMesh,
			MaterialOverride = mat,
			CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
			Visible = false,
		};
		AddChild(mi);
		return mi;
	}

	/// <summary>格子中心的世界坐标（贴地表并略抬高）。</summary>
	private Vector3 CellWorld(int x, int lat)
	{
		int w = _data.Width;
		int h = _data.Height;
		int row = h - 1 - lat;
		return new Vector3(x + 0.5f - w * 0.5f, _cellTop[row * w + x] + PathLift, row + 0.5f - h * 0.5f);
	}

	private void HandlePathClick(int cx, int lat)
	{
		// 已显示路线：再次点击清除
		if (_path != null)
		{
			ClearPath();
			SetStatus("已清除寻路显示。");
			return;
		}

		// 第一次点击：起点
		if (_pathSx < 0)
		{
			_pathSx = cx;
			_pathSy = lat;
			_pathStartMi.Position = CellWorld(cx, lat) + new Vector3(0f, 0.2f, 0f);
			_pathStartMi.Visible = true;
			SetStatus($"已选定起点 ({cx}, {lat})，请点击终点。");
			return;
		}

		// 第二次点击：终点，计算并绘制
		if (!PathFinder.Find(_data, _pathSx, _pathSy, cx, lat, out var path, out float cost, out string error))
		{
			SetStatus("寻路失败：" + error);
			return;
		}

		_path = path;
		_pathCost = cost;
		_pathKm = PathFinder.LengthKm(_data, path);

		_pathEndMi.Position = CellWorld(cx, lat) + new Vector3(0f, 0.2f, 0f);
		_pathEndMi.Visible = true;
		BuildPathLine();

		var mid = path[path.Count / 2];
		_pathLabel.Text = $"总长度 {_pathKm:F0} 公里\n总代价 {_pathCost:F1}";
		_pathLabel.Position = CellWorld(mid.x, mid.lat) + new Vector3(0f, 3.0f, 0f);
		_pathLabel.Visible = true;

		SetStatus($"寻路完成：总长度 {_pathKm:F0} 公里，总代价 {_pathCost:F1}。再次点击清除。");
	}

	private void BuildPathLine()
	{
		var verts = new List<Vector3>();
		for (int i = 1; i < _path.Count; i++)
		{
			Vector3 a = CellWorld(_path[i - 1].x, _path[i - 1].lat);
			Vector3 b = CellWorld(_path[i].x, _path[i].lat);
			Vector3 dir = new Vector3(b.X - a.X, 0f, b.Z - a.Z);
			if (dir.LengthSquared() < 1e-6f)
				continue;
			Vector3 side = new Vector3(-dir.Z, 0f, dir.X).Normalized() * PathHalfWidth;

			Vector3 a0 = a - side;
			Vector3 a1 = a + side;
			Vector3 b0 = b - side;
			Vector3 b1 = b + side;
			verts.Add(a0); verts.Add(a1); verts.Add(b1);
			verts.Add(a0); verts.Add(b1); verts.Add(b0);
		}

		if (verts.Count == 0)
		{
			_pathMi.Mesh = null;
			_pathMi.Visible = false;
			return;
		}

		var arrays = new Godot.Collections.Array();
		arrays.Resize((int)Mesh.ArrayType.Max);
		arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
		var mesh = new ArrayMesh();
		mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
		_pathMi.Mesh = mesh;
		_pathMi.Visible = true;
	}

	/// <summary>清除寻路的起点、终点、路线与标注。</summary>
	private void ClearPath()
	{
		_pathSx = -1;
		_pathSy = -1;
		_path = null;
		_pathCost = 0f;
		_pathKm = 0;
		if (_pathMi != null)
		{
			_pathMi.Mesh = null;
			_pathMi.Visible = false;
			_pathStartMi.Visible = false;
			_pathEndMi.Visible = false;
			_pathLabel.Visible = false;
		}
	}
}
