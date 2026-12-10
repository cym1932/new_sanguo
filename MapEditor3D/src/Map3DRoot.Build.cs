using System;
using System.Collections.Generic;
using Godot;

namespace MapEditor3D;

/// <summary>
/// 3D 模型构建：地形网格（半格细分 + 斜坡）、地表采样、地形装饰、城池建模。
/// 每格顶面平坦；相邻格子高度不同时，较高格子靠近边界的半格内形成斜坡下降到较低格子。
/// </summary>
public partial class Map3DRoot
{
	/// <summary>高度等级 0~6 对应的顶面高度（世界单位，1 单位 = 1 格）。</summary>
	private static readonly float[] LevelHeights = { 0.1f, 1.2f, 2.6f, 4.4f, 7.0f, 10.5f, 15.0f };
	private const float PlateauHeight = 9.0f;
	private const float WaterHeight = -0.6f;
	private const float OceanHeight = -1.5f;

	private sealed class CityView
	{
		public CityInfo City;
		public Node3D Node;
		public Label3D Label;
	}

	private MeshInstance3D _terrainMi;
	private MeshInstance3D _waterMi;
	private PlaneMesh _waterMesh;
	private MultiMeshInstance3D _peakMmi;
	private MultiMeshInstance3D _rockMmi;
	private CylinderMesh _peakMesh;
	private SphereMesh _rockMesh;
	private Node3D _citiesRoot;
	private MeshInstance3D _ring;
	private CylinderMesh _ringMesh;
	private MeshInstance3D _brushBox;
	private BoxMesh _brushBoxMesh;
	private MeshInstance3D _selBox;
	private BoxMesh _selBoxMesh;

	/// <summary>各格子顶面高度（显示行 row 排列：index = row * Width + cx）。</summary>
	private float[] _cellTop = Array.Empty<float>();
	/// <summary>半格细分网格的高度，(2W+1) × (2H+1)，index = j * _subS + i。</summary>
	private float[] _subY = Array.Empty<float>();
	private int _subS;
	private readonly List<CityView> _cityViews = new();

	private StandardMaterial3D _terrainMat;
	private StandardMaterial3D _waterMat;
	private StandardMaterial3D _peakMat;
	private StandardMaterial3D _rockMat;
	private StandardMaterial3D _wallMat;
	private StandardMaterial3D _roofMat;
	private StandardMaterial3D _capitalRoofMat;
	private StandardMaterial3D _platformMat;
	private StandardMaterial3D _ringMat;
	private StandardMaterial3D _selMat;

	private void BuildWorldNodes()
	{
		_terrainMat = new StandardMaterial3D
		{
			VertexColorUseAsAlbedo = true,
			Roughness = 0.95f,
			CullMode = BaseMaterial3D.CullModeEnum.Disabled,
		};
		_waterMat = new StandardMaterial3D
		{
			Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
			AlbedoColor = new Color(0.2f, 0.5f, 0.85f, 0.45f),
			Roughness = 0.15f,
			Metallic = 0.2f,
			CullMode = BaseMaterial3D.CullModeEnum.Disabled,
		};
		_peakMat = new StandardMaterial3D { AlbedoColor = new Color(0.52f, 0.47f, 0.42f), Roughness = 0.95f };
		_rockMat = new StandardMaterial3D { AlbedoColor = new Color(0.32f, 0.32f, 0.36f), Roughness = 0.9f };
		_wallMat = new StandardMaterial3D { AlbedoColor = new Color(0.86f, 0.82f, 0.72f), Roughness = 0.8f };
		_roofMat = new StandardMaterial3D { AlbedoColor = new Color(0.55f, 0.18f, 0.14f), Roughness = 0.7f };
		_capitalRoofMat = new StandardMaterial3D
		{
			AlbedoColor = new Color(0.95f, 0.75f, 0.2f),
			Metallic = 0.6f,
			Roughness = 0.4f,
		};
		_platformMat = new StandardMaterial3D { AlbedoColor = new Color(0.45f, 0.45f, 0.47f), Roughness = 0.9f };
		_ringMat = new StandardMaterial3D
		{
			AlbedoColor = new Color(0.3f, 0.9f, 1f, 0.5f),
			Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
			ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
		};
		_selMat = new StandardMaterial3D
		{
			AlbedoColor = new Color(1f, 0.85f, 0.2f, 0.35f),
			Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
			ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
		};

		_terrainMi = new MeshInstance3D { Name = "Terrain", MaterialOverride = _terrainMat };
		AddChild(_terrainMi);

		_waterMesh = new PlaneMesh();
		_waterMi = new MeshInstance3D
		{
			Name = "Water",
			Mesh = _waterMesh,
			MaterialOverride = _waterMat,
			CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
		};
		AddChild(_waterMi);

		// 山峰（山地）与岩石（不可通行、高原边缘）。平原不放装饰。
		_peakMesh = new CylinderMesh { TopRadius = 0.08f, BottomRadius = 0.7f, Height = 3.0f, RadialSegments = 6 };
		_peakMesh.Material = _peakMat;
		_rockMesh = new SphereMesh { Radius = 0.5f, Height = 0.8f, RadialSegments = 6, Rings = 3 };
		_rockMesh.Material = _rockMat;

		_peakMmi = new MultiMeshInstance3D { Name = "Peaks" };
		_rockMmi = new MultiMeshInstance3D { Name = "Rocks" };
		AddChild(_peakMmi);
		AddChild(_rockMmi);

		_citiesRoot = new Node3D { Name = "Cities" };
		AddChild(_citiesRoot);

		_ringMesh = new CylinderMesh
		{
			TopRadius = 0.5f,
			BottomRadius = 0.5f,
			Height = 0.08f,
			RadialSegments = 32,
		};
		_ringMesh.Material = _ringMat;
		_ring = new MeshInstance3D { Name = "Cursor", Mesh = _ringMesh, Visible = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
		AddChild(_ring);

		// 正方形画笔光标（边长由 _brushSize 决定，每帧更新尺寸）
		_brushBoxMesh = new BoxMesh { Size = new Vector3(1f, 0.08f, 1f) };
		_brushBoxMesh.Material = _ringMat;
		_brushBox = new MeshInstance3D { Name = "BrushSquare", Mesh = _brushBoxMesh, Visible = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
		AddChild(_brushBox);

		_selBoxMesh = new BoxMesh { Size = new Vector3(1f, 0.12f, 1f) };
		_selBoxMesh.Material = _selMat;
		_selBox = new MeshInstance3D { Name = "Selection", Mesh = _selBoxMesh, Visible = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
		AddChild(_selBox);
	}

	// ------------------------------------------------------------
	// 高度与颜色
	// ------------------------------------------------------------

	private static float CellHeight(byte terrain, byte elevation)
	{
		if (terrain == 2) return WaterHeight;
		if (terrain == 3) return OceanHeight;
		if (terrain == 4 || elevation == 10) return PlateauHeight;
		return LevelHeights[Math.Clamp((int)elevation, 0, 6)];
	}

	private static Color CellColor(byte terrain, byte elevation, int cx, int row)
	{
		float jit = (Hash01(cx, row, 7) - 0.5f) * 0.06f;
		int lv = Math.Clamp((int)elevation, 0, 6);
		float k = lv / 6f;
		Color c;
		switch (terrain)
		{
			case 0: c = new Color(0.34f + 0.10f * k, 0.55f - 0.02f * k, 0.24f + 0.03f * k); break;
			case 1: c = new Color(0.46f + 0.03f * k, 0.40f, 0.33f); break;
			case 2: c = new Color(0.18f, 0.42f, 0.72f); break;
			case 3: c = new Color(0.07f, 0.24f, 0.52f); break;
			case 4: c = new Color(0.80f, 0.70f, 0.48f); break;
			default: c = new Color(0.30f, 0.30f, 0.33f); break;
		}
		return new Color(c.R + jit, c.G + jit, c.B + jit);
	}

	/// <summary>确定性伪随机数 [0,1)，用于装饰物的摆放与朝向。</summary>
	private static float Hash01(int x, int y, uint salt)
	{
		unchecked
		{
			uint h = (uint)x * 374761393u + (uint)y * 668265263u + salt * 2246822519u;
			h = (h ^ (h >> 13)) * 1274126177u;
			h ^= h >> 16;
			return (h & 0xFFFFFFu) / 16777216f;
		}
	}

	/// <summary>世界坐标 (x,z) 处的地表高度（双线性插值于半格网格）；超出地图返回 NaN。</summary>
	private float SurfaceAt(float x, float z)
	{
		int w = _data.Width;
		int h = _data.Height;
		float gi = (x + w * 0.5f) * 2f;
		float gj = (z + h * 0.5f) * 2f;
		int maxI = 2 * w;
		int maxJ = 2 * h;
		if (gi < 0f || gj < 0f || gi > maxI || gj > maxJ)
			return float.NaN;

		int i0 = Math.Min((int)gi, maxI - 1);
		int j0 = Math.Min((int)gj, maxJ - 1);
		float fi = gi - i0;
		float fj = gj - j0;
		int s = _subS;
		float y00 = _subY[j0 * s + i0];
		float y10 = _subY[j0 * s + i0 + 1];
		float y01 = _subY[(j0 + 1) * s + i0];
		float y11 = _subY[(j0 + 1) * s + i0 + 1];
		float a = y00 + (y10 - y00) * fi;
		float b = y01 + (y11 - y01) * fi;
		return a + (b - a) * fj;
	}

	/// <summary>
	/// 足迹中心的世界坐标。(x0, y0) 为最南西角的纬度索引（lat），sw/sh 为宽高（格）。
	/// 高度取足迹中心所在格子的顶面高度。
	/// </summary>
	private Vector3 FootprintWorldCenter(int x0, int y0, int sw, int sh)
	{
		int w = _data.Width;
		int h = _data.Height;
		float cxC = x0 + sw * 0.5f;
		float czC = h - y0 - sh * 0.5f;
		int cx = Math.Clamp(Mathf.FloorToInt(cxC), 0, w - 1);
		int row = Math.Clamp(Mathf.FloorToInt(czC), 0, h - 1);
		return new Vector3(cxC - w * 0.5f, _cellTop[row * w + cx], czC - h * 0.5f);
	}

	// ------------------------------------------------------------
	// 地形网格（半格细分，斜坡）
	// ------------------------------------------------------------

	private void RebuildTerrain()
	{
		if (_data == null)
			return;

		int w = _data.Width;
		int h = _data.Height;

		// 1) 每格顶面高度与颜色
		_cellTop = new float[w * h];
		var cellCol = new Color[w * h];
		for (int row = 0; row < h; row++)
		{
			for (int cx = 0; cx < w; cx++)
			{
				int src = (h - 1 - row) * w + cx;
				byte t = _data.Terrain[src];
				byte e = _data.Elevation[src];
				int ri = row * w + cx;
				_cellTop[ri] = CellHeight(t, e);
				cellCol[ri] = CellColor(t, e, cx, row);
			}
		}

		// 2) 半格细分网格高度。
		//    顶点 (i, j) 归属其右/上格子 owner；格子中心 (奇数索引) 取顶面高度；
		//    位于格子左/下边界 (偶数索引) 的顶点取“较低邻格”的高度，
		//    因此高低差被压缩到较高格子的半格内，形成斜坡。
		int s = 2 * w + 1;
		int sj = 2 * h + 1;
		_subS = s;
		_subY = new float[s * sj];
		var verts = new Vector3[s * sj];
		var cols = new Color[s * sj];
		for (int j = 0; j < sj; j++)
		{
			for (int i = 0; i < s; i++)
			{
				int cx = Math.Min(i / 2, w - 1);
				int cz = Math.Min(j / 2, h - 1);
				int owner = cz * w + cx;
				float y = _cellTop[owner];
				if (i % 2 == 0 && i / 2 >= 1 && i / 2 < w)
					y = Math.Min(y, _cellTop[cz * w + cx - 1]);
				if (j % 2 == 0 && j / 2 >= 1 && j / 2 < h)
					y = Math.Min(y, _cellTop[(cz - 1) * w + cx]);

				int vi = j * s + i;
				_subY[vi] = y;
				verts[vi] = new Vector3(i * 0.5f - w * 0.5f, y, j * 0.5f - h * 0.5f);
				cols[vi] = cellCol[owner];
			}
		}

		// 3) 法线（相邻采样间距为 0.5）
		var norms = new Vector3[s * sj];
		for (int j = 0; j < sj; j++)
		{
			for (int i = 0; i < s; i++)
			{
				int il = Math.Max(i - 1, 0);
				int ir = Math.Min(i + 1, s - 1);
				int jd = Math.Max(j - 1, 0);
				int ju = Math.Min(j + 1, sj - 1);
				float dydx = (_subY[j * s + ir] - _subY[j * s + il]) / ((ir - il) * 0.5f);
				float dydz = (_subY[ju * s + i] - _subY[jd * s + i]) / ((ju - jd) * 0.5f);
				norms[j * s + i] = new Vector3(-dydx, 1f, -dydz).Normalized();
			}
		}

		// 4) 三角形索引
		var idx = new int[(s - 1) * (sj - 1) * 6];
		int k = 0;
		for (int j = 0; j < sj - 1; j++)
		{
			for (int i = 0; i < s - 1; i++)
			{
				int a = j * s + i;
				int b = a + 1;
				int c = a + s;
				int d = c + 1;
				idx[k++] = a;
				idx[k++] = c;
				idx[k++] = b;
				idx[k++] = b;
				idx[k++] = c;
				idx[k++] = d;
			}
		}

		var arrays = new Godot.Collections.Array();
		arrays.Resize((int)Mesh.ArrayType.Max);
		arrays[(int)Mesh.ArrayType.Vertex] = verts;
		arrays[(int)Mesh.ArrayType.Normal] = norms;
		arrays[(int)Mesh.ArrayType.Color] = cols;
		arrays[(int)Mesh.ArrayType.Index] = idx;

		var mesh = new ArrayMesh();
		mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
		_terrainMi.Mesh = mesh;

		_waterMesh.Size = new Vector2(w + 30f, h + 30f);

		RebuildProps();
	}

	// ------------------------------------------------------------
	// 地形装饰：山地山峰（缩小）、不可通行与高原岩石。平原无装饰。
	// ------------------------------------------------------------

	private void RebuildProps()
	{
		if (_data == null)
			return;

		int w = _data.Width;
		int h = _data.Height;
		var peaks = new List<Transform3D>();
		var rocks = new List<Transform3D>();

		for (int row = 0; row < h; row++)
		{
			for (int cx = 0; cx < w; cx++)
			{
				int src = (h - 1 - row) * w + cx;
				byte t = _data.Terrain[src];
				byte e = _data.Elevation[src];

				float x = cx + 0.5f - w * 0.5f;
				float z = row + 0.5f - h * 0.5f;
				float y = _cellTop[row * w + cx];
				float r1 = Hash01(cx, row, 1);
				float r2 = Hash01(cx, row, 2);
				float r3 = Hash01(cx, row, 3);

				switch (t)
				{
					case 1:
						if (r1 < 0.30f)
						{
							float s = 0.3f + 0.06f * Math.Min((int)e, 6) + 0.2f * r3;
							peaks.Add(MakeXf(new Vector3(x, y + 1.5f * s, z), r2, new Vector3(s, s, s)));
						}
						break;
					case 4:
						if (r1 < 0.05f)
						{
							float s = 0.6f + 0.5f * r3;
							rocks.Add(MakeXf(new Vector3(x, y + 0.25f * s, z), r2, new Vector3(s, s * 0.8f, s)));
						}
						break;
					case 5:
						if (r1 < 0.12f)
						{
							float s = 0.8f + 1.0f * r3;
							rocks.Add(MakeXf(new Vector3(x, y + 0.25f * s, z), r2, new Vector3(s, s * 0.9f, s)));
						}
						break;
				}
			}
		}

		_peakMmi.Multimesh = BuildMultiMesh(_peakMesh, peaks);
		_rockMmi.Multimesh = BuildMultiMesh(_rockMesh, rocks);
	}

	private static Transform3D MakeXf(Vector3 pos, float yawFrac, Vector3 scale)
	{
		Basis b = Basis.Identity.Rotated(Vector3.Up, yawFrac * Mathf.Pi * 2f).Scaled(scale);
		return new Transform3D(b, pos);
	}

	private static MultiMesh BuildMultiMesh(Mesh mesh, List<Transform3D> xs)
	{
		var mm = new MultiMesh
		{
			TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
			Mesh = mesh,
			InstanceCount = xs.Count,
		};
		for (int i = 0; i < xs.Count; i++)
			mm.SetInstanceTransform(i, xs[i]);
		return mm;
	}

	// ------------------------------------------------------------
	// 城池建模
	// ------------------------------------------------------------

	private void RebuildCities()
	{
		foreach (CityView v in _cityViews)
			v.Node.QueueFree();
		_cityViews.Clear();

		if (_data == null)
			return;

		foreach (CityInfo c in _data.Cities)
		{
			Node3D node = BuildCityNode(c, out Label3D label);
			_citiesRoot.AddChild(node);
			_cityViews.Add(new CityView { City = c, Node = node, Label = label });
		}
	}

	private Node3D BuildCityNode(CityInfo c, out Label3D label)
	{
		float sw = c.SizeW;
		float sh = c.SizeH;
		float wallH = 0.6f + 0.25f * Math.Clamp((int)c.Level, 1, 10);
		float footW = sw * 0.9f;
		float footD = sh * 0.9f;
		bool cap = c.IsCapital;

		var node = new Node3D
		{
			Name = "City_" + c.Name,
			Position = FootprintWorldCenter(c.TopLeftX, c.TopLeftY, c.SizeW, c.SizeH),
		};

		node.AddChild(new MeshInstance3D
		{
			Name = "Platform",
			Mesh = new BoxMesh { Size = new Vector3(sw + 0.3f, 0.12f, sh + 0.3f), Material = _platformMat },
			Position = new Vector3(0f, 0.06f, 0f),
		});
		node.AddChild(new MeshInstance3D
		{
			Name = "Walls",
			Mesh = new BoxMesh { Size = new Vector3(footW, wallH, footD), Material = _wallMat },
			Position = new Vector3(0f, 0.12f + wallH * 0.5f, 0f),
		});
		float roofR = Math.Max(footW, footD) * 0.55f;
		node.AddChild(new MeshInstance3D
		{
			Name = "Roof",
			Mesh = new CylinderMesh
			{
				TopRadius = 0f,
				BottomRadius = roofR,
				Height = 1.2f,
				RadialSegments = 4,
				Material = cap ? _capitalRoofMat : _roofMat,
			},
			Position = new Vector3(0f, 0.12f + wallH + 0.6f, 0f),
			Rotation = new Vector3(0f, Mathf.Pi * 0.25f, 0f),
		});
		if (cap)
		{
			// 都城加一座金色望楼
			node.AddChild(new MeshInstance3D
			{
				Name = "Tower",
				Mesh = new BoxMesh { Size = new Vector3(0.7f, 2.2f, 0.7f), Material = _capitalRoofMat },
				Position = new Vector3(footW * 0.25f, 0.12f + wallH + 1.1f, footD * 0.25f),
			});
		}

		label = new Label3D
		{
			Name = "Label",
			Text = c.Name,
			FontSize = 40,
			PixelSize = 0.03f,
			Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
			NoDepthTest = true,
			OutlineSize = 8,
			OutlineModulate = new Color(0f, 0f, 0f, 0.9f),
			Modulate = cap ? new Color(1f, 0.85f, 0.3f) : new Color(1f, 1f, 1f),
			Position = new Vector3(0f, wallH + 3.0f + sh * 0.2f, 0f),
			Visible = true,
		};
		node.AddChild(label);
		return node;
	}
}
