namespace ZeroPinyin.Tests;

/// <summary>查询缓存：淘汰语义、容量上限与搜索串长度上限。</summary>
public class MatcherCacheTests {
	[Fact]
	public void CacheHit_ShouldReturnSameInstance() {
		var matcher = new PinyinMatcher(HanziPinyinMap.Default);
		Assert.Same(matcher.Compile("yangmao"), matcher.Compile("yangmao"));
	}

	[Fact]
	public void Cache_ShouldEvictOldestWhenFull() {
		var matcher = new PinyinMatcher(HanziPinyinMap.Default);
		var first = matcher.Compile("pinyin_0");
		for (var i = 1; i < 1024; i++) {
			_ = matcher.Compile($"pinyin_{i}");
		}

		// 第 1025 条插入前必须淘汰最旧条目（pinyin_0），否则环槽与字典失配
		Assert.NotSame(first, matcher.Compile("pinyin_0"));
		Assert.InRange(matcher.CachedEntryCount, 1, 1024);
	}

	[Fact]
	public void Cache_ShouldStayWithinLimitUnderMixedSizes() {
		var matcher = new PinyinMatcher(HanziPinyinMap.Default);
		for (var i = 0; i < 700; i++) {
			_ = matcher.Compile($"a{i}");
		}

		// 大查询（63 字符 → 数百 KB 转移矩阵）会一次淘汰多条，随后继续插入验证不超限、不漂移
		_ = matcher.Compile(new string('a', 63));
		for (var i = 0; i < 900; i++) {
			_ = matcher.Compile($"b{i}");
		}

		Assert.InRange(matcher.CachedEntryCount, 1, 1024);
		Assert.Same(matcher.Compile("b899"), matcher.Compile("b899"));
	}

	[Fact]
	public void SearchLongerThan63_ShouldThrowArgumentException() {
		var matcher = new PinyinMatcher(HanziPinyinMap.Default);
		Assert.Throws<ArgumentException>(() => matcher.Compile(new string('a', 64)));
		// 含调符时先归一化再校验长度，不能因写入 64 字符缓冲区而越界
		Assert.Throws<ArgumentException>(() => matcher.Compile(new string('á', 64)));
		Assert.Throws<ArgumentException>(() => matcher.Contains("文本", new string('á', 64)));
	}

	[Fact]
	public void SearchOf63Chars_ShouldCompile() {
		var matcher = new PinyinMatcher(HanziPinyinMap.Default);
		var q = matcher.Compile(new string('a', 63));
		Assert.Equal(63, q.SearchText.Length);
	}
}
