namespace ZeroPinyin;

/// <summary>拼音匹配配置（总入口）：模糊音与拼写归一。</summary>
public sealed class PinyinConfig {
	/// <summary>模糊音配置（声母/韵母模糊音、汉字精确匹配）。</summary>
	public FuzzyConfig Fuzzy { get; init; } = FuzzyConfig.Default;

	/// <summary>拼写归一配置（ü 的正词法写法与输入法 v/ue 写法的等价关系）。</summary>
	public SpellingConfig Spelling { get; init; } = SpellingConfig.Default;

	/// <summary>默认匹配配置（模糊音开启，拼写按《汉语拼音方案》与输入法 v 惯例归一）。</summary>
	public static PinyinConfig Default { get; } = new();
}
