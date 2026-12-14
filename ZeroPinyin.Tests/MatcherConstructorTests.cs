namespace ZeroPinyin.Tests;

/// <summary>构造函数重载解析：<c>null</c> 归 <see cref="PinyinConfig"/> 重载，<see cref="FuzzyConfig"/> 实例归模糊音重载。</summary>
public class MatcherConstructorTests {
	[Fact]
	public void NullArgument_ShouldResolveToPinyinConfigOverload() {
		// OverloadResolutionPriority：new(map, null) 必须解析到 PinyinConfig? 重载（而不是 FuzzyConfig 重载）
		var matcher = new PinyinMatcher(HanziPinyinMap.Default, null);
		Assert.True(matcher.Contains("羊毛", "yangmao"));
		Assert.False(matcher.Contains("羊毛", "yangmao5"));
	}

	[Fact]
	public void FuzzyConfigOverload_ShouldEqualExplicitPinyinConfig() {
		var fuzzy = new FuzzyConfig { EnableFuzzyInitials = false, EnableFuzzyFinals = false };
		var viaFuzzy = new PinyinMatcher(HanziPinyinMap.Default, fuzzy);
		var viaConfig = new PinyinMatcher(HanziPinyinMap.Default, new PinyinConfig { Fuzzy = fuzzy });

		Assert.True(viaFuzzy.Contains("知识", "zhishi"));
		Assert.False(viaFuzzy.Contains("知识", "zisi"));
		Assert.Equal(viaConfig.Contains("知识", "zisi"), viaFuzzy.Contains("知识", "zisi"));
		Assert.Equal(viaConfig.Contains("知识", "zhishi"), viaFuzzy.Contains("知识", "zhishi"));
	}

	[Fact]
	public void FuzzyConfigOverload_ShouldRejectNull() {
		Assert.Throws<ArgumentNullException>(
			() => new PinyinMatcher(HanziPinyinMap.Default, (FuzzyConfig)null!));
	}
}
