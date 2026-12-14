namespace ZeroPinyin.Tests;

/// <summary>拼写归一配置测试：默认只认方案写法与「v 代替显式 ü」，三个开关分别放宽输入法写法。</summary>
public class SpellingConfigTests {
	/// <summary>宽松档：额外接受输入法的 j/q/x/y 后 v 写法（xve = xue、jv = ju、yv = yu）。</summary>
	static private readonly PinyinMatcher _vLenient = new(HanziPinyinMap.Default, new PinyinConfig {
		Spelling = SpellingConfig.Lenient
	});

	/// <summary>开启 lue/nue 容错档。</summary>
	static private readonly PinyinMatcher _ueLenient = new(HanziPinyinMap.Default, new PinyinConfig {
		Spelling = new() { AcceptUeForUmlautAfterLn = true }
	});

	static private readonly PinyinMatcher _strict = new(HanziPinyinMap.Default, new PinyinConfig {
		Spelling = SpellingConfig.Strict
	});

	#region 默认配置：v 只代替显式 ü，j/q/x/y 后必须写 u

	[Theory]
	[InlineData("学", "xue", true)]     // 规范写法（j/q/x/y 后省略两点）
	[InlineData("学", "xüe", false)]    // 方案里该位置写作 u，「显式 ü」不是合法拼写
	[InlineData("学", "xüé", false)]
	[InlineData("学", "xve", false)]    // v 代替的是省略两点后的 u，默认不接受
	[InlineData("学", "xve2", false)]
	[InlineData("玉", "yu", true)]
	[InlineData("玉", "yü", false)]
	[InlineData("玉", "yv", false)]
	[InlineData("居", "ju", true)]
	[InlineData("居", "jü", false)]
	[InlineData("居", "jv", false)]
	[InlineData("军", "jun", true)]
	[InlineData("军", "jǖn", false)]
	[InlineData("军", "jvn", false)]
	[InlineData("群", "qun", true)]
	[InlineData("群", "qün", false)]
	[InlineData("群", "qvn", false)]
	[InlineData("虚", "xu", true)]
	[InlineData("虚", "xü", false)]
	[InlineData("虚", "xv", false)]
	[InlineData("月", "yue", true)]
	[InlineData("月", "yüè", false)]
	[InlineData("月", "yue4", true)]
	[InlineData("月", "yve4", false)]
	[InlineData("宣", "xuan", true)]
	[InlineData("宣", "xüan", false)]
	[InlineData("宣", "xvan", false)]
	public void Default_ShouldOnlyAcceptCanonicalUmlautSpelling(string text, string search, bool expected) {
		Assert.Equal(expected, PinyinMatcher.Default.Contains(text, search));
	}

	[Theory]
	[InlineData("略", "lue", false)]   // 默认严格：ue 不等于 üe
	[InlineData("略", "lue4", false)]
	[InlineData("略", "lve", true)]    // v 代替显式 ü：lüe 的键盘写法
	[InlineData("略", "lüe", true)]
	[InlineData("虐", "nue", false)]
	[InlineData("虐", "nve", true)]
	[InlineData("路", "lue", false)]   // lue 是 lüe 的写法，不是 lu
	[InlineData("奴", "nue", false)]
	public void Default_ShouldRejectUeForUmlautAfterLn(string text, string search, bool expected) {
		Assert.Equal(expected, PinyinMatcher.Default.Contains(text, search));
	}

	#endregion

	#region 宽松档 Lenient：额外接受 j/q/x/y 后的 v 写法

	[Theory]
	[InlineData("学", "xve", true)]
	[InlineData("学", "xve2", true)]
	[InlineData("学", "xue", true)]
	[InlineData("玉", "yv", true)]
	[InlineData("居", "jv", true)]
	[InlineData("军", "jvn", true)]
	[InlineData("群", "qvn", true)]
	[InlineData("虚", "xv", true)]
	[InlineData("月", "yve4", true)]
	[InlineData("宣", "xvan", true)]
	[InlineData("学", "xüe", true)]    // 显式 ü 归一到 v 后，再由 v=u 别名接受
	[InlineData("月", "yüè", true)]
	[InlineData("居", "jü", true)]
	[InlineData("略", "lue", false)]   // Lenient 不包含 lue/nue 容错
	public void Lenient_ShouldAcceptVForUmlautAfterJqxy(string text, string search, bool expected) {
		Assert.Equal(expected, _vLenient.Contains(text, search));
	}

	#endregion

	#region 开启 AcceptUeForUmlautAfterLn：lue = lve = lüe

	[Theory]
	[InlineData("略", "lue", true)]
	[InlineData("略", "lue4", true)]
	[InlineData("略", "lve", true)]
	[InlineData("略", "lüe", true)]
	[InlineData("略", "lue3", false)]   // 音调仍需相符
	[InlineData("略", "lu", false)]     // 始终不接受 lu 前缀
	[InlineData("虐", "nue", true)]
	[InlineData("虐", "nue4", true)]
	[InlineData("虐", "nve4", true)]
	[InlineData("虐", "nu", false)]
	[InlineData("掠夺", "lueduo", true)] // 多音节逐段归一
	[InlineData("略新", "luexin", true)]
	[InlineData("虐略", "nuelue", true)] // 同一串内两处 üe
	[InlineData("路额", "lue", true)]    // 原有的 lu + e 拆读仍然可用
	[InlineData("路", "lue", false)]     // 但 lu 类汉字不会被 lue 命中
	public void Lenient_ShouldAcceptUeForUmlautAfterLn(string text, string search, bool expected) {
		Assert.Equal(expected, _ueLenient.Contains(text, search));
	}

	[Fact]
	public void Lenient_ShouldLocateMatchRange() {
		Assert.Equal(new Range(1, 2), _ueLenient.FindFirstMatch("我略了", "lue"));
		Assert.Equal(new Range(0, 2), _ueLenient.FindFirstMatch("略新", "luexin"));
	}

	[Theory]
	[InlineData("学", "xue", true)]
	[InlineData("学", "xve", false)]  // 只开 l/n 的 ue 档，不影响 j/q/x/y 后的 v
	[InlineData("学", "xüe", false)]
	[InlineData("玉", "yv", false)]
	[InlineData("居", "jv", false)]
	public void UeLenient_ShouldNotAffectJqxyV(string text, string search, bool expected) {
		Assert.Equal(expected, _ueLenient.Contains(text, search));
	}

	[Fact]
	public void BothSwitches_ShouldCombine() {
		var both = new PinyinMatcher(HanziPinyinMap.Default, new PinyinConfig {
			Spelling = new() { AcceptVForUmlautAfterJqxy = true, AcceptUeForUmlautAfterLn = true }
		});
		Assert.True(both.Contains("学", "xve"));
		Assert.True(both.Contains("学", "xüe"));
		Assert.True(both.Contains("略", "lue"));
		Assert.True(both.Contains("虐", "nue"));
		Assert.False(both.Contains("路", "lue")); // 拆读 lu+e 不因开关而改变
	}

	#endregion

	#region 严格档：与默认一致

	[Theory]
	[InlineData("学", "xue", true)]
	[InlineData("学", "xve", false)]
	[InlineData("学", "xüe", false)]
	[InlineData("玉", "yu", true)]
	[InlineData("玉", "yv", false)]
	[InlineData("略", "lve", true)]
	[InlineData("略", "lüe", true)]
	[InlineData("略", "lue", false)]
	public void Strict_ShouldOnlyAcceptCanonicalSpelling(string text, string search, bool expected) {
		Assert.Equal(expected, _strict.Contains(text, search));
	}

	#endregion

	#region Parse 与数据构建跟随配置

	[Theory]
	[InlineData("lue", "lue")]  // 默认严格：ue 保持为韵母 ue
	[InlineData("nue", "nue")]
	[InlineData("lve", "lve")]
	[InlineData("xve", "xve")]  // 字面 v 不归一（数据表示法是 x + üe，与 xue 不同键）
	[InlineData("jv", "jv")]
	[InlineData("xüe", "xve")]  // 显式 ü 只写作 v；j/q/x 后规范写法是 xue，xve 不等于 xue
	[InlineData("jü", "jv")]
	[InlineData("yüe", "yve")]
	[InlineData("lüe", "lve")]  // l/n 后的显式 ü 即规范 üe
	public void Parse_Default_ShouldMapExplicitUmlautToV(string input, string expected) {
		var syl = PinyinParser.Parse(input);
		Assert.True(syl.IsValid, input);
		Assert.Equal(expected, syl.Numbered);
	}

	[Theory]
	[InlineData("lue", "lve")]   // 开启后归一到韵母表的 ve
	[InlineData("lue4", "lve4")]
	[InlineData("nue", "nve")]
	[InlineData("nue4", "nve4")]
	[InlineData("lu4", "lu4")]   // u 本身是韵母，不得改写
	[InlineData("nu3", "nu3")]
	public void Parse_Lenient_ShouldNormalizeUeAfterLn(string input, string expected) {
		var syl = PinyinParser.Parse(input, new SpellingConfig { AcceptUeForUmlautAfterLn = true });
		Assert.True(syl.IsValid, input);
		Assert.Equal(expected, syl.Numbered);
	}

	[Theory]
	[InlineData("xve", "xue")]
	[InlineData("xve2", "xue2")]
	[InlineData("jv", "ju")]
	[InlineData("qvn2", "qun2")]
	[InlineData("yv4", "yu4")]
	[InlineData("xvan", "xuan")]
	public void Parse_VLenient_ShouldNormalizeVAfterJqxy(string input, string expected) {
		var syl = PinyinParser.Parse(input, SpellingConfig.Lenient);
		Assert.True(syl.IsValid, input);
		Assert.Equal(expected, syl.Numbered);
	}

	[Fact]
	public void Parse_ShouldFollowSpellingConfig() {
		// 默认：j/q/x/y 后的字面 v 不归一（xve/yv 与 xue/yu 不同键）
		Assert.Equal("xve", PinyinParser.Parse("xve").Numbered);
		Assert.Equal("yv", PinyinParser.Parse("yv").Numbered);

		// 显式 ü 在所有档位都只写作 v（j/q/x/y 后的规范写法是 u，xve 不等于 xue）
		Assert.Equal("xve", PinyinParser.Parse("xüe").Numbered);
		Assert.Equal("xve", PinyinParser.Parse("xüe", SpellingConfig.Strict).Numbered);
		Assert.Equal("yv", PinyinParser.Parse("yü").Numbered);
		Assert.Equal("lve", PinyinParser.Parse("lüe").Numbered);

		// 宽松：v 写法归一为 u 写法
		Assert.Equal("xue", PinyinParser.Parse("xve", SpellingConfig.Lenient).Numbered);
		Assert.Equal("yu", PinyinParser.Parse("yv", SpellingConfig.Lenient).Numbered);

		// 规范写法在两种配置下都有效
		Assert.Equal("xue", PinyinParser.Parse("xue", SpellingConfig.Strict).Numbered);
		Assert.Equal("yu", PinyinParser.Parse("yu", SpellingConfig.Strict).Numbered);
	}

	[Fact]
	public void ParseSyllables_ShouldFollowSpellingConfig() {
		Span<PinyinSyllable> buf = stackalloc PinyinSyllable[16];

		Assert.Equal(1, PinyinParser.ParseSyllables("xve", buf, SpellingConfig.Lenient));
		Assert.Equal("xue", buf[0].Numbered);

		Assert.Equal(1, PinyinParser.ParseSyllables("xüe", buf));
		Assert.Equal("xve", buf[0].Numbered);

		Assert.Equal(1, PinyinParser.ParseSyllables("lue", buf, new SpellingConfig { AcceptUeForUmlautAfterLn = true }));
		Assert.Equal("lve", buf[0].Numbered);

		// 默认档 lue 不走 üe 归一，保持 l + ue 的原样拼写
		Assert.Equal(1, PinyinParser.ParseSyllables("lue", buf));
		Assert.Equal("lue", buf[0].Numbered);
	}

	[Fact]
	public void SupersetProperty_DefaultAcceptedImpliesLenientAccepted() {
		string[] queries = ["xue", "xve", "xüe", "ju", "jv", "jü", "yu", "yv", "lve", "lüe", "nv", "nu", "lue", "nue", "lun", "zhongguo", "yangmao"];
		string[] texts = ["学", "玉", "居", "略", "虐", "女", "路", "额", "中国", "羊毛", "一轮又一轮", "摩托罗拉v3"];
		foreach (var text in texts) {
			foreach (var search in queries) {
				if (!_strict.Contains(text, search)) {
					continue;
				}

				Assert.True(_vLenient.Contains(text, search), $"{text}/{search}");
				Assert.True(_ueLenient.Contains(text, search), $"{text}/{search}");
			}
		}
	}

	[Fact]
	public void DataSpelling_ShouldFollowConfig() {
		// 便捷构造：映射表与查询使用同一份拼写配置
		var lenient = new PinyinConfig { Spelling = new() { AcceptUeForUmlautAfterLn = true } };
		var m = new PinyinMatcher("U+7565: lue\nU+8650: nue", lenient);
		Assert.True(m.Contains("略", "lue"));
		Assert.True(m.Contains("略", "lve"));
		Assert.True(m.Contains("略", "lüe"));
		Assert.True(m.Contains("虐", "nue"));
		Assert.True(m.Contains("虐", "nve"));

		// 严格模式下数据里的 lue 保持 ue 拼写：只有 lue 命中，lve 不命中
		var strictMap = new PinyinMatcher(new HanziPinyinMap("U+7565: lue"));
		Assert.True(strictMap.Contains("略", "lue"));
		Assert.False(strictMap.Contains("略", "lve"));
	}

	#endregion
}
