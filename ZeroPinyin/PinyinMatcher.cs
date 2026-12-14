using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace ZeroPinyin;

/// <summary>
/// 拼音匹配器：编译搜索串并缓存，提供多模式拼音匹配。
/// 所有匹配方法零内存分配，线程安全（缓存命中无锁）。
/// </summary>
public sealed class PinyinMatcher {
	private readonly HanziPinyinMap _map;
	private readonly PinyinPrefixData _prefixData;
	private readonly PinyinConfig _config;

	private readonly ConcurrentDictionary<string, PinyinQuery> _cache = new(StringComparer.Ordinal);
	private readonly ConcurrentDictionary<string, PinyinQuery>.AlternateLookup<ReadOnlySpan<char>> _cacheLookup;

	// 环形 FIFO 缓存：条数上限 1024，另设总字节预算（长查询的转移矩阵可达数百 KB，只按条数限制会放大到数百 MB）
	private const int MaxCacheEntries = 1024;
	private const int FifoMask = MaxCacheEntries - 1;
	private const long CacheBudgetBytes = 64L << 20;
	private readonly string?[] _fifoKeys = new string?[MaxCacheEntries];
	private int _fifoHead;
	private int _fifoCount;
	private long _cachedBytes;
	private readonly Lock _lock = new();

	// 单字段：引用读取原子，避免双字段在弱内存序下错配（新串 + 旧查询）
	private PinyinQuery? _lastQuery;

	[ThreadStatic]
	static private (PinyinMatcher m, string s, PinyinQuery q) _tLast;

	/// <summary>使用默认拼音数据与默认模糊配置的单例匹配器。</summary>
	public static PinyinMatcher Default { get; } = new(HanziPinyinMap.Default);

	/// <summary>
	/// 使用拼音数据文本创建匹配器（映射表按同一配置构建，数据与查询的拼写归一保持一致）。
	/// </summary>
	/// <param name="pinyinData">拼音数据文本（格式见 <see cref="HanziPinyinMap"/>）。</param>
	/// <param name="config">匹配配置，为 null 时使用 <see cref="PinyinConfig.Default"/>。</param>
	public PinyinMatcher(ReadOnlySpan<char> pinyinData, PinyinConfig? config = null)
		: this(new HanziPinyinMap(pinyinData, (config ?? PinyinConfig.Default).Spelling), config ?? PinyinConfig.Default) { }

	/// <summary>
	/// 使用映射表与模糊音配置创建匹配器（ü 拼写归一取 <see cref="SpellingConfig.Default"/>）。
	/// 需要同时指定 ü 拼写归一时请改用 <see cref="PinyinMatcher(HanziPinyinMap, PinyinConfig?)"/>。
	/// </summary>
	/// <param name="map">汉字拼音映射表。</param>
	/// <param name="fuzzy">模糊音配置。</param>
	public PinyinMatcher(HanziPinyinMap map, FuzzyConfig fuzzy)
		: this(map, ToPinyinConfig(fuzzy)) { }

	/// <summary>
	/// 使用映射表创建匹配器（<paramref name="config"/> 为 null 时使用 <see cref="PinyinConfig.Default"/>）。
	/// 注意：映射表构建时的 <see cref="HanziPinyinMap.Spelling"/> 决定数据侧写法归一，
	/// 应与配置的 <see cref="PinyinConfig.Spelling"/> 一致，否则数据侧与查询侧的写法可能对不上。
	/// </summary>
	/// <param name="map">汉字拼音映射表。</param>
	/// <param name="config">匹配配置（模糊音与 ü 拼写归一），为 null 时使用 <see cref="PinyinConfig.Default"/>。</param>
	[OverloadResolutionPriority(1)] // 让 (map, null) 解析到本重载
	public PinyinMatcher(HanziPinyinMap map, PinyinConfig? config = null) {
		config ??= PinyinConfig.Default;
		_map = map;
		_config = config;
		_prefixData = PrefixMapBuilder.Build(map, config.Fuzzy);
		_cacheLookup = _cache.GetAlternateLookup<ReadOnlySpan<char>>();
	}

	private static PinyinConfig ToPinyinConfig(FuzzyConfig fuzzy) {
		ArgumentNullException.ThrowIfNull(fuzzy);
		return new PinyinConfig { Fuzzy = fuzzy };
	}

	/// <summary>
	/// 编译搜索串为查询对象（结果缓存，相同搜索串返回同一实例）。
	/// 搜索串支持声调符号（如 "yángmáo"）与 ü（如 "lü"），自动规范化：声调转为尾部数字，显式 ü 写作 v。
	/// 《汉语拼音方案》规定 ü 只出现在 n/l 后（nü、lüe），j/q/x/y 后写作 u、零声母写作 yu；
	/// 因此 j/q/x/y 后写 v（"xve"）或写 ü（"xüe"）都不等于规范写法 "xue"，
	/// 是否接受由 <see cref="SpellingConfig.AcceptVForUmlautAfterJqxy"/> 决定（默认关闭，
	/// <see cref="SpellingConfig.Lenient"/> 开启后 "xve"/"xüe" = "xue"）；l/n 后的 ue 写法默认不等同 üe，
	/// 需开启 <see cref="SpellingConfig.AcceptUeForUmlautAfterLn"/> 才接受（"lue" = "lve"、"nue" = "nve"）。
	/// </summary>
	/// <param name="search">拼音搜索串。</param>
	/// <returns>编译后的查询。</returns>
	public PinyinQuery Compile(ReadOnlySpan<char> search) => GetOrCompileSpan(search);

	/// <summary>判断文本中是否包含搜索串的拼音匹配。</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public bool Contains(ReadOnlySpan<char> text, ReadOnlySpan<char> search) =>
		search.IsEmpty || !text.IsEmpty && GetOrCompileSpan(search).Contains(text);

	/// <summary>统计文本中不重叠匹配的数量。</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public int CountMatches(ReadOnlySpan<char> text, ReadOnlySpan<char> search) =>
		search.IsEmpty || text.IsEmpty ? 0 : GetOrCompileSpan(search).CountMatches(text);

	/// <summary>判断文本是否以搜索串的拼音匹配开始。</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public bool StartsWith(ReadOnlySpan<char> text, ReadOnlySpan<char> search) =>
		search.IsEmpty || !text.IsEmpty && GetOrCompileSpan(search).StartsWith(text);

	/// <summary>判断文本是否以搜索串的拼音匹配结束。</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public bool EndsWith(ReadOnlySpan<char> text, ReadOnlySpan<char> search) =>
		search.IsEmpty || !text.IsEmpty && GetOrCompileSpan(search).EndsWith(text);

	/// <summary>判断整个文本是否与搜索串完全匹配。</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public bool IsMatch(ReadOnlySpan<char> text, ReadOnlySpan<char> search) =>
		search.IsEmpty ? text.IsEmpty : !text.IsEmpty && GetOrCompileSpan(search).IsMatch(text);

	/// <summary>
	/// 返回文本中第一个匹配的起始索引，无匹配时返回 -1；空搜索串返回 0。
	/// </summary>
	/// <param name="text">待搜索文本。</param>
	/// <param name="search">拼音搜索串。</param>
	/// <returns>匹配起始索引，或 -1。</returns>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public int FindFirstIndex(ReadOnlySpan<char> text, ReadOnlySpan<char> search) =>
		search.IsEmpty ? 0 : text.IsEmpty ? -1 : GetOrCompileSpan(search).FindFirstIndex(text);

	/// <summary>
	/// 返回文本中第一个匹配的完整区间（Start..End，End 不含），无匹配时返回 null。
	/// 可用 <c>text[result.Value]</c> 零分配获取匹配切片（先判空）；空搜索串返回 0..0。
	/// </summary>
	/// <param name="text">待搜索文本。</param>
	/// <param name="search">拼音搜索串。</param>
	/// <returns>匹配区间；无匹配时为 null。</returns>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public Range? FindFirstMatch(ReadOnlySpan<char> text, ReadOnlySpan<char> search) =>
		search.IsEmpty ? new Range(0, 0) : text.IsEmpty ? null : GetOrCompileSpan(search).FindFirstMatch(text);

	/// <summary>
	/// 枚举文本中所有不重叠匹配的区间，零分配；Current 为 System.Range（可用 text[Current] 切片）。
	/// </summary>
	/// <param name="text">待搜索文本。</param>
	/// <param name="search">拼音搜索串。</param>
	/// <returns>匹配区间枚举器。</returns>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public PinyinQuery.MatchEnumerator AllMatches(ReadOnlySpan<char> text, ReadOnlySpan<char> search) =>
		GetOrCompileSpan(search).AllMatches(text);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private PinyinQuery GetOrCompileSpan(ReadOnlySpan<char> search) {
		if (search.Length > PinyinQuery.MaxSearchLength) {
			throw new ArgumentException($"搜索字符串过长（最多 {PinyinQuery.MaxSearchLength} 个字符）", nameof(search));
		}

		var last = _lastQuery;
		if (last is not null && search.SequenceEqual(last.SearchText)) {
			return last;
		}

		var t = _tLast;
		if (t.m == this && t.s is not null && search.SequenceEqual(t.s)) {
			return t.q;
		}

		if (PinyinParser.NeedsNormalization(search)) {
			Span<char> buf = stackalloc char[64];
			var normLen = PinyinParser.RemoveToneMarks(search, buf);
			return GetOrCompileSlow(buf[..normLen]);
		}

		return GetOrCompileSlow(search);
	}

	private PinyinQuery GetOrCompileSlow(ReadOnlySpan<char> search) {
		if (_cacheLookup.TryGetValue(search, out var q)) {
			SetLast(q);
			return q;
		}

		q = new(search, _map, _prefixData, _config);

		lock (_lock) {
			if (_cacheLookup.TryGetValue(search, out var existing)) {
				return SetLast(existing);
			}

			var needed = q.EstimatedBytes;
			while (_fifoCount > 0 && (_fifoCount >= MaxCacheEntries || _cachedBytes + needed > CacheBudgetBytes)) {
				var oldest = _fifoKeys[_fifoHead];
				_fifoKeys[_fifoHead] = null;
				_fifoHead = _fifoHead + 1 & FifoMask;
				if (oldest is not null && _cache.TryRemove(oldest, out var evicted)) {
					_cachedBytes -= evicted.EstimatedBytes;
				}

				_fifoCount--;
			}

			if (_cache.TryAdd(q.SearchText, q)) {
				_cachedBytes += needed;
				_fifoKeys[_fifoHead + _fifoCount & FifoMask] = q.SearchText;
				_fifoCount++;
			}
		}

		return SetLast(q);
	}

	/// <summary>当前缓存的查询对象数（测试用）。</summary>
	internal int CachedEntryCount => _cache.Count;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private PinyinQuery SetLast(PinyinQuery q) {
		_lastQuery = q;
		_tLast = (this, q.SearchText, q);
		return q;
	}
}