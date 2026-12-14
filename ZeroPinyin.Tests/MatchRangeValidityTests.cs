namespace ZeroPinyin.Tests;

/// <summary>回归：FindFirstMatch / AllMatches 的区间必须真实可匹配，起点不能是已失活路径留下的过期位置。</summary>
public class MatchRangeValidityTests {
	private readonly PinyinMatcher _matcher = PinyinMatcher.Default;

	[Theory]
	[InlineData("是从中国", "zhongguo", 2, 4)]
	[InlineData("用友u8", "yu", 1, 3)]
	[InlineData("郁郁而终", "yue", 1, 3)]
	[InlineData("摩托罗拉v3", "nv", 3, 5)]
	[InlineData("羊毛出在羊身上", "yangmao", 0, 2)]
	public void FindFirstMatch_ShouldReturnValidRange(string text, string search, int start, int end) {
		var range = _matcher.FindFirstMatch(text, search);
		Assert.NotNull(range);
		Assert.Equal(start, range.Value.Start.Value);
		Assert.Equal(end, range.Value.End.Value);
		Assert.Equal(range.Value.Start.Value, _matcher.FindFirstIndex(text, search));
		Assert.True(_matcher.IsMatch(text[range.Value], search));
	}

	[Fact]
	public void DefaultSearch_LueShouldNotMatchLve() {
		// 默认严格档：lue 不是 lve 的写法（需开启 AcceptUeForUmlautAfterLn）
		Assert.Equal(0, _matcher.CountMatches("马克波罗与略", "lue"));
		Assert.Null(_matcher.FindFirstMatch("马克波罗与略", "lue"));
		Assert.True(_matcher.Contains("马克波罗与略", "lve"));
	}

	[Theory]
	[InlineData("zhongguo", "是从中国")]
	[InlineData("yue", "郁郁而终")]
	[InlineData("nv", "摩托罗拉v3")]
	[InlineData("yangmao", "羊毛出在羊身上")]
	[InlineData("zhongguoren", "中国人们")]
	[InlineData("lve", "策略性的")]
	[InlineData("lun", "一轮又一轮")]
	public void AllMatches_ShouldOnlyYieldValidNonOverlappingRanges(string search, string text) {
		var prevEnd = 0;
		var count = 0;
		foreach (var range in _matcher.AllMatches(text, search)) {
			Assert.True(range.Start.Value >= prevEnd, $"区间重叠：{range}");
			Assert.True(_matcher.IsMatch(text[range], search), $"区间不可匹配：{range} @ '{text}'");
			prevEnd = range.End.Value;
			count++;
		}

		Assert.Equal(_matcher.CountMatches(text, search), count);
	}
}
