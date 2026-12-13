using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace CharacterEditor;

/// <summary>
/// 武将属性的一项（统率/武力/智力/政治/魅力之一）的全部字段。
/// 字段名与 武将数据/generals.json 保持一致。
/// </summary>
public class AttrData
{
	[JsonPropertyName("标准值")] public int Standard { get; set; }
	[JsonPropertyName("初始值")] public int Init { get; set; }
	[JsonPropertyName("顶峰值")] public int Peak { get; set; }
	[JsonPropertyName("顶峰到达时间")] public int PeakAge { get; set; }
	[JsonPropertyName("上限")] public int Cap { get; set; }
	[JsonPropertyName("衰减开始时间")] public int DecayStart { get; set; }
	[JsonPropertyName("衰减结束时间")] public int DecayEnd { get; set; }
	[JsonPropertyName("衰减量")] public int DecayAmount { get; set; }

	/// <summary>玩家开局时对该属性的初始观测均值。</summary>
	[JsonPropertyName("初始均值")] public int InitialMean { get; set; }

	/// <summary>玩家开局时对该属性的初始观测标准差。</summary>
	[JsonPropertyName("初始标准差")] public int InitialSd { get; set; }

	/// <summary>按字段索引读取：与 GeneralEditor.FieldNames 顺序一致。</summary>
	public int Get(int index) => index switch
	{
		0 => Standard,
		1 => Init,
		2 => Peak,
		3 => PeakAge,
		4 => Cap,
		5 => DecayStart,
		6 => DecayEnd,
		7 => DecayAmount,
		8 => InitialMean,
		9 => InitialSd,
		_ => 0,
	};

	public void Set(int index, int value)
	{
		switch (index)
		{
			case 0: Standard = value; break;
			case 1: Init = value; break;
			case 2: Peak = value; break;
			case 3: PeakAge = value; break;
			case 4: Cap = value; break;
			case 5: DecayStart = value; break;
			case 6: DecayEnd = value; break;
			case 7: DecayAmount = value; break;
			case 8: InitialMean = value; break;
			case 9: InitialSd = value; break;
		}
	}
}

/// <summary>成长类型信息（只读展示，保存时原样写回）。</summary>
public class GrowthProfile
{
	[JsonPropertyName("类型")] public string Type { get; set; }
	[JsonPropertyName("主属性")] public string MainAttribute { get; set; }
	[JsonPropertyName("早衰")] public List<string> EarlyDecay { get; set; } = new();
}

/// <summary>一名武将的记录。</summary>
public class GeneralRecord
{
	[JsonPropertyName("id")] public int Id { get; set; }
	/// <summary>完整姓名（与 姓+名 保持一致）。</summary>
	[JsonPropertyName("name")] public string Name { get; set; } = "";
	[JsonPropertyName("姓")] public string Surname { get; set; } = "";
	[JsonPropertyName("名")] public string GivenName { get; set; } = "";
	[JsonPropertyName("字")] public string Zi { get; set; } = "";
	[JsonPropertyName("介绍")] public string Intro { get; set; } = "";
	[JsonPropertyName("出生年")] public int? BirthYear { get; set; }
	[JsonPropertyName("寿命")] public int? Lifespan { get; set; }
	[JsonPropertyName("登场年")] public int? DebutYear { get; set; }
	[JsonPropertyName("登场年龄")] public int DebutAge { get; set; }
	[JsonPropertyName("growth_profile")] public GrowthProfile GrowthProfile { get; set; } = new();
	[JsonPropertyName("属性")] public Dictionary<string, AttrData> Attributes { get; set; } = new();

	/// <summary>隐藏属性：文化、道德、野心、勇气，取值 0~5 的固定值。</summary>
	[JsonPropertyName("隐藏属性")] public Dictionary<string, int> Hidden { get; set; } = new();
}
