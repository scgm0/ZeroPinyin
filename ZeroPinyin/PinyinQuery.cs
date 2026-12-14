using System.Buffers;
using System.Collections;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ZeroPinyin;

/// <summary>
/// 编译后的拼音查询（不可变）：持有 NFA 转换矩阵并提供多模式匹配，全部方法零内存分配。
/// </summary>
public sealed class PinyinQuery {
	/// <summary>搜索串原文（规范化后）。</summary>
	public string SearchText { get; }

	/// <summary>搜索串的最大字符数（受 64 位状态位图限制）。</summary>
	internal const int MaxSearchLength = 63;

	private readonly int _searchLength;
	private readonly int _shift;
	private readonly ulong _acceptMask;
	/// <summary>状态转移矩阵（$classCount \times stride$ 字节）：(cls, s) 为目标状态的相对位图（第 k 位 = 推进 k 个字符），
	/// 读取时左移 s 位得绝对状态位；相对位比绝对位（ulong）省 8 倍内存。</summary>
	private readonly byte[] _transitions;
	private readonly SearchValues<char>? _fastForwardChars;
	private readonly int _estimatedBytes;
	private readonly HanziPinyinMap _map;

	private readonly ulong _exactMatchMask;
	private readonly char[]? _exactChars;

	/// <summary>
	/// 编译搜索串（通常通过 <see cref="PinyinMatcher.Compile"/> 获得，带缓存）。
	/// </summary>
	/// <param name="search">拼音搜索串（不超过 63 个字符）。</param>
	/// <param name="map">汉字拼音映射表。</param>
	/// <param name="prefixData">拼音前缀索引。</param>
	/// <param name="config">模糊配置（拼写归一按 <see cref="SpellingConfig.Default"/>）。</param>
	public PinyinQuery(ReadOnlySpan<char> search, HanziPinyinMap map, PinyinPrefixData prefixData, FuzzyConfig config)
		: this(search, map, prefixData, new PinyinConfig { Fuzzy = config }) { }

	/// <summary>
	/// 编译搜索串（通常通过 <see cref="PinyinMatcher.Compile"/> 获得，带缓存）。
	/// </summary>
	/// <param name="search">拼音搜索串（不超过 63 个字符）。</param>
	/// <param name="map">汉字拼音映射表。</param>
	/// <param name="prefixData">拼音前缀索引。</param>
	/// <param name="config">匹配配置（模糊音与 ü 拼写归一）。</param>
	[OverloadResolutionPriority(1)] // 让 new PinyinQuery(..., null) 解析到本重载，而不是 FuzzyConfig 重载
	public PinyinQuery(ReadOnlySpan<char> search, HanziPinyinMap map, PinyinPrefixData prefixData, PinyinConfig config) {
		if (search.Length > MaxSearchLength) {
			throw new ArgumentException($"搜索字符串过长（最多 {MaxSearchLength} 个字符）");
		}

		SearchText = search.ToString();
		var searchLength = _searchLength = search.Length;
		_map = map;
		var stateCount = searchLength + 1;
		_acceptMask = 1UL << searchLength;
		var classCount = map.ClassCount;

		var stride = (int)BitOperations.RoundUpToPowerOf2((uint)stateCount);
		_shift = BitOperations.TrailingZeroCount((uint)stride);

		_transitions = new byte[classCount * stride];

		var fuzzy = config.Fuzzy;
		var exactHanzi = fuzzy.ExactMatchForHanzi;
		var umlautAsU = config.Spelling.AcceptVForUmlautAfterJqxy;
		var umlautAsVe = config.Spelling.AcceptUeForUmlautAfterLn;
		ulong exactMatchMask = 0;
		char[]? exactChars = null;

		// 状态 0 有转移的类（位图）
		Span<ulong> zeroClasses = stackalloc ulong[(classCount + 63) >> 6];

		for (var s = 0; s < searchLength; s++) {
			var c = search[s];
			var lowerClass = map.CharToClass[c];
			var isPinyin = IsPinyinChar(c);

			if (exactHanzi && !isPinyin && c >= 256) {
				exactMatchMask |= 1UL << (s + 1);
				exactChars ??= new char[64];
				exactChars[s + 1] = c;

				if (lowerClass != 0) {
					_transitions[(lowerClass << _shift) + s] |= 2;
					if (s == 0) {
						zeroClasses[lowerClass >> 6] |= 1UL << (lowerClass & 63);
					}
				}
			} else {
				if (lowerClass != 0) {
					_transitions[(lowerClass << _shift) + s] |= 2;
					if (s == 0) {
						zeroClasses[lowerClass >> 6] |= 1UL << (lowerClass & 63);
					}
				}

				if (isPinyin) {
					var maxLen = Math.Min(7, searchLength - s);
					ulong encoded = 0;
					int aliasShift = -1;   // ü 别名替换的字节位移（-1 表示当前前缀无需替换）
					ulong aliasChar = 0;

					for (var len = 1; len <= maxLen; len++) {
						ulong b = search[s + len - 1];
						if (b is >= 'A' and <= 'Z') {
							b |= 0x20;
						} else if (b == 'Ê') {
							b = 'ê';
						}

						encoded |= b << (len - 1) * 8;

						// 输入法写法（按配置启用）：j/q/x/y 后的 v 视同 u、l/n 后的 ue 视同 üe；
						// 显式 ü 已归一为 v，与字面 v 同规则。单个音节至多一处 ü，故只替换一处。
						if (aliasShift < 0) {
							if (umlautAsU && b == 'v' && len > 1 && PinyinParser.IsUmlautInitial(LowerAscii(search[s + len - 2]))) {
								aliasShift = (len - 1) * 8;
								aliasChar = 'u';
							} else if (umlautAsVe && b == 'e' && len >= 3 && search[s + len - 2] is 'u' or 'U' && LowerAscii(search[s + len - 3]) is 'l' or 'n') {
								aliasShift = (len - 2) * 8;
								aliasChar = 'v';
							}
						}

						var isEnd = s + len == searchLength;
						ApplyPrefix(encoded, s, len, isEnd, prefixData, zeroClasses);
						if (aliasShift >= 0) {
							// 别名保持粘性：已替换的字节对更长的前缀（含尾随音调数字）继续生效
							ApplyPrefix(encoded & ~(0xFFUL << aliasShift) | aliasChar << aliasShift, s, len, isEnd, prefixData, zeroClasses);
						}
					}
				} else if (c >= 256 && lowerClass >= 256) {
					var rangeC = map.ClassRanges[lowerClass];
					var sylsC = map.FlatSyllables.AsSpan(rangeC.Offset, rangeC.Count);

					for (var cls = 256; cls < classCount; cls++) {
						var rangeOther = map.ClassRanges[cls];
						var sylsOther = map.FlatSyllables.AsSpan(rangeOther.Offset, rangeOther.Count);

						// 命中即跳出双层循环（C# 15 标签跳转）
						var match = false;
						matchOther:
						for (var i = 0; i < sylsC.Length; i++) {
							var searchSyl = sylsC[i];
							for (var j = 0; j < sylsOther.Length; j++) {
								if (IsFuzzyEqual(searchSyl, sylsOther[j], fuzzy)) {
									match = true;
									break matchOther;
								}
							}
						}

						if (match) {
							_transitions[(cls << _shift) + s] |= 2;
							if (s == 0) {
								zeroClasses[cls >> 6] |= 1UL << (cls & 63);
							}
						}
					}
				}
			}
		}

		_exactMatchMask = exactMatchMask;
		_exactChars = exactChars;

		// 快速字符集只取「状态 0 有转移」的类，借类→字符索引免去每次编译扫描 65536 个码位
		var classCharOffsets = map.ClassCharOffsets;
		var classChars = map.ClassChars;
		var charCount = 0;
		for (var w = 0; w < zeroClasses.Length; w++) {
			var bits = zeroClasses[w];
			while (bits != 0) {
				var cls = (w << 6) + BitOperations.TrailingZeroCount(bits);
				bits &= bits - 1;
				charCount += classCharOffsets[cls + 1] - classCharOffsets[cls];
			}
		}

		var hasAscii = false;
		if (charCount > 0) {
			char[]? rented = null;
			scoped Span<char> scSpan;
			if (charCount <= 2048) {
				scSpan = stackalloc char[charCount];
			} else {
				scSpan = rented = ArrayPool<char>.Shared.Rent(charCount);
			}

			var idx = 0;
			for (var w = 0; w < zeroClasses.Length; w++) {
				var bits = zeroClasses[w];
				while (bits != 0) {
					var cls = (w << 6) + BitOperations.TrailingZeroCount(bits);
					bits &= bits - 1;
					var nextFrom0 = (ulong)_transitions[cls << _shift];
					if (nextFrom0 == 0) {
						continue;
					}

					// 本类只要存在非汉字精确匹配的转移，整类字符都能起步
					if (exactMatchMask == 0 || (nextFrom0 & ~exactMatchMask) != 0) {
						var end = classCharOffsets[cls + 1];
						for (var p = classCharOffsets[cls]; p < end; p++) {
							var chr = classChars[p];
							if (chr < 256) {
								hasAscii = true;
							}

							scSpan[idx++] = chr;
						}

						continue;
					}

					// 否则只有搜索串中的精确汉字能起步（与 FilterExact 同语义）
					var exactBits = nextFrom0 & exactMatchMask;
					while (exactBits != 0) {
						var st = BitOperations.TrailingZeroCount(exactBits);
						exactBits &= exactBits - 1;
						var ch = exactChars![st];
						var duplicate = false;
						for (var q = 0; q < idx; q++) {
							if (scSpan[q] == ch) {
								duplicate = true;
								break;
							}
						}

						if (!duplicate) {
							scSpan[idx++] = ch;
						}
					}
				}
			}

			_fastForwardChars = SearchValues.Create(scSpan[..idx]);
			if (rented is not null) {
				ArrayPool<char>.Shared.Return(rented);
			}
		}

		// 估算表面积供缓存字节预算：SearchValues 含 ASCII 且集合较大时约 62KB，否则约 4-6KB
		_estimatedBytes = _transitions.Length
			+ (charCount == 0 ? 0 : hasAscii ? 66_000 : 6_000)
			+ (exactChars is null ? 0 : 128);
	}

	/// <summary>估算的托管内存占用（字节），用于匹配器缓存的容量控制。</summary>
	internal int EstimatedBytes => _estimatedBytes;

	/// <summary>将搜索串中 [s, s+len) 前缀的编码键写入转换矩阵（内部实现）；s 为 0 时同时记录「状态 0 有转移的类」。</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private void ApplyPrefix(ulong encoded, int s, int len, bool isEnd, PinyinPrefixData prefixData, Span<ulong> zeroClasses) {
		var keys = isEnd ? prefixData.EndKeys : prefixData.IntKeys;
		var ranges = isEnd ? prefixData.EndRanges : prefixData.IntRanges;
		var values = isEnd ? prefixData.EndValues : prefixData.IntValues;
		var idx = len == 1 ? prefixData.SingleCharRanges[(byte)encoded] : keys.AsSpan().BinarySearch(encoded);
		if (idx < 0) {
			return;
		}

		var range = ranges[idx];
		var mask = (byte)(1 << len);
		var endIdx = range.Offset + range.Count;
		for (var i = range.Offset; i < endIdx; i++) {
			var cls = values[i];
			_transitions[(cls << _shift) + s] |= mask;
			if (s == 0) {
				zeroClasses[cls >> 6] |= 1UL << (cls & 63);
			}
		}
	}

	/// <summary>汉字精确匹配：清除搜索串字符与文本字符不一致的状态位（无精确要求时直接返回）。</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private ulong FilterExact(ulong next, char textChar) {
		var exactCheck = next & _exactMatchMask;
		if (exactCheck == 0) {
			return next;
		}

		ref var exactCharsRef = ref MemoryMarshal.GetArrayDataReference(_exactChars!);
		do {
			var s = BitOperations.TrailingZeroCount(exactCheck);
			exactCheck &= exactCheck - 1;
			if (textChar != Unsafe.Add(ref exactCharsRef, s)) {
				next &= ~(1UL << s);
			}
		} while (exactCheck != 0);

		return next;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	static private char LowerAscii(char c) => c is >= 'A' and <= 'Z' ? (char)(c | 0x20) : c;

	/// <summary>判断文本中是否包含搜索串的拼音匹配。</summary>
	[SkipLocalsInit]
	public bool Contains(ReadOnlySpan<char> text) {
		if (text.IsEmpty || _fastForwardChars is null) {
			return false;
		}

		ulong current = 0, acceptMask = _acceptMask;
		int shift = _shift, len = text.Length;

		ref var textRef = ref MemoryMarshal.GetReference(text);
		ref var charToClassRef = ref MemoryMarshal.GetArrayDataReference(_map.CharToClass);
		ref var transRef = ref MemoryMarshal.GetArrayDataReference(_transitions);

		for (var i = 0; i < len; i++) {
			if (current == 0) {
				var pos = text[i..].IndexOfAny(_fastForwardChars);
				if (pos < 0) {
					return false;
				}

				i += pos;
			}

			var charCls = Unsafe.Add(ref charToClassRef, Unsafe.Add(ref textRef, i));
			ref var stateTransRef = ref Unsafe.Add(ref transRef, (nint)charCls << shift);
			var next = (ulong)stateTransRef;
			var bits = current & ~acceptMask;
			while (bits != 0) {
				var s = BitOperations.TrailingZeroCount(bits);
				bits &= bits - 1;
				next |= (ulong)Unsafe.Add(ref stateTransRef, s) << s;
			}

			next = FilterExact(next, Unsafe.Add(ref textRef, i));

			if ((next & acceptMask) != 0) {
				return true;
			}

			current = next;
		}

		return false;
	}

	/// <summary>统计文本中不重叠匹配的数量。</summary>
	[SkipLocalsInit]
	public int CountMatches(ReadOnlySpan<char> text) {
		if (text.IsEmpty || _fastForwardChars is null) {
			return 0;
		}

		var matchCount = 0;
		ulong current = 0, acceptMask = _acceptMask;
		int shift = _shift, len = text.Length;

		ref var textRef = ref MemoryMarshal.GetReference(text);
		ref var charToClassRef = ref MemoryMarshal.GetArrayDataReference(_map.CharToClass);
		ref var transRef = ref MemoryMarshal.GetArrayDataReference(_transitions);

		for (var i = 0; i < len; i++) {
			if (current == 0) {
				var pos = text[i..].IndexOfAny(_fastForwardChars);
				if (pos < 0) {
					return matchCount;
				}

				i += pos;
			}

			var charCls = Unsafe.Add(ref charToClassRef, Unsafe.Add(ref textRef, i));
			ref var stateTransRef = ref Unsafe.Add(ref transRef, (nint)charCls << shift);
			var next = (ulong)stateTransRef;
			var bits = current & ~acceptMask;
			while (bits != 0) {
				var s = BitOperations.TrailingZeroCount(bits);
				bits &= bits - 1;
				next |= (ulong)Unsafe.Add(ref stateTransRef, s) << s;
			}

			next = FilterExact(next, Unsafe.Add(ref textRef, i));

			if ((next & acceptMask) != 0) {
				matchCount++;
				current = 0;
			} else {
				current = next;
			}
		}

		return matchCount;
	}

	/// <summary>
	/// 返回文本中第一个匹配的起始索引，无匹配时返回 -1。
	/// 匹配区间为不重叠语义（与 <see cref="CountMatches"/> 一致）。
	/// </summary>
	/// <param name="text">待搜索文本。</param>
	/// <returns>匹配起始索引，或 -1。</returns>
	[SkipLocalsInit]
	public int FindFirstIndex(ReadOnlySpan<char> text) {
		if (text.IsEmpty || _fastForwardChars is null) {
			return -1;
		}

		ulong current = 0, acceptMask = _acceptMask;
		int shift = _shift, len = text.Length;

		ref var textRef = ref MemoryMarshal.GetReference(text);
		ref var charToClassRef = ref MemoryMarshal.GetArrayDataReference(_map.CharToClass);
		ref var transRef = ref MemoryMarshal.GetArrayDataReference(_transitions);

		// 每步重算活状态的起点，不能沿用上一轮的旧值（失活路径留下的起点会让区间起点报早）
		Span<int> startPos = stackalloc int[64];
		Span<int> nextStart = stackalloc int[64];
		Span<uint> seen = stackalloc uint[64];
		seen.Clear(); // [SkipLocalsInit] 下必须显式清零
		var stamp = 0u;

		for (var i = 0; i < len; i++) {
			if (current == 0) {
				var pos = text[i..].IndexOfAny(_fastForwardChars);
				if (pos < 0) {
					return -1;
				}

				i += pos;
			}

			var charCls = Unsafe.Add(ref charToClassRef, Unsafe.Add(ref textRef, i));
			ref var stateTransRef = ref Unsafe.Add(ref transRef, (nint)charCls << shift);
			var next = (ulong)stateTransRef;
			stamp++;

			var initBits = next;
			while (initBits != 0) {
				var t = BitOperations.TrailingZeroCount(initBits);
				initBits &= initBits - 1;
				seen[t] = stamp;
				nextStart[t] = i;
			}

			var bits = current & ~acceptMask;
			while (bits != 0) {
				var s = BitOperations.TrailingZeroCount(bits);
				bits &= bits - 1;
				var rowBits = (ulong)Unsafe.Add(ref stateTransRef, s) << s;
				var cand = startPos[s];
				var newBits = rowBits;
				while (newBits != 0) {
					var t = BitOperations.TrailingZeroCount(newBits);
					newBits &= newBits - 1;
					if (seen[t] != stamp) {
						seen[t] = stamp;
						nextStart[t] = cand;
					} else if (cand < nextStart[t]) {
						nextStart[t] = cand;
					}
				}

				next |= rowBits;
			}

			next = FilterExact(next, Unsafe.Add(ref textRef, i));

			if ((next & acceptMask) != 0) {
				return nextStart[_searchLength];
			}

			var tmpPos = startPos;
			startPos = nextStart;
			nextStart = tmpPos;
			current = next;
		}

		return -1;
	}

	/// <summary>
	/// 返回文本中第一个匹配的完整区间（Start..End，End 不含），无匹配时返回 null。
	/// 可用 <c>text[result.Value]</c> 零分配获取匹配切片（先判空）。
	/// </summary>
	/// <param name="text">待搜索文本。</param>
	/// <returns>匹配区间；无匹配时为 null。</returns>
	[SkipLocalsInit]
	public Range? FindFirstMatch(ReadOnlySpan<char> text) {
		if (text.IsEmpty || _fastForwardChars is null) {
			return null;
		}

		ulong current = 0, acceptMask = _acceptMask;
		int shift = _shift, len = text.Length;

		ref var textRef = ref MemoryMarshal.GetReference(text);
		ref var charToClassRef = ref MemoryMarshal.GetArrayDataReference(_map.CharToClass);
		ref var transRef = ref MemoryMarshal.GetArrayDataReference(_transitions);

		Span<int> startPos = stackalloc int[64];
		Span<int> nextStart = stackalloc int[64];
		Span<uint> seen = stackalloc uint[64];
		seen.Clear(); // [SkipLocalsInit] 下必须显式清零
		var stamp = 0u;

		for (var i = 0; i < len; i++) {
			if (current == 0) {
				var pos = text[i..].IndexOfAny(_fastForwardChars);
				if (pos < 0) {
					return null;
				}

				i += pos;
			}

			var charCls = Unsafe.Add(ref charToClassRef, Unsafe.Add(ref textRef, i));
			ref var stateTransRef = ref Unsafe.Add(ref transRef, (nint)charCls << shift);
			var next = (ulong)stateTransRef;
			stamp++;

			var initBits = next;
			while (initBits != 0) {
				var t = BitOperations.TrailingZeroCount(initBits);
				initBits &= initBits - 1;
				seen[t] = stamp;
				nextStart[t] = i;
			}

			var bits = current & ~acceptMask;
			while (bits != 0) {
				var s = BitOperations.TrailingZeroCount(bits);
				bits &= bits - 1;
				var rowBits = (ulong)Unsafe.Add(ref stateTransRef, s) << s;
				var cand = startPos[s];
				var newBits = rowBits;
				while (newBits != 0) {
					var t = BitOperations.TrailingZeroCount(newBits);
					newBits &= newBits - 1;
					if (seen[t] != stamp) {
						seen[t] = stamp;
						nextStart[t] = cand;
					} else if (cand < nextStart[t]) {
						nextStart[t] = cand;
					}
				}

				next |= rowBits;
			}

			next = FilterExact(next, Unsafe.Add(ref textRef, i));

			if ((next & acceptMask) != 0) {
				return new(nextStart[_searchLength], i + 1);
			}

			var tmpPos = startPos;
			startPos = nextStart;
			nextStart = tmpPos;
			current = next;
		}

		return null;
	}

	/// <summary>
	/// 枚举文本中所有不重叠匹配的区间（与 <see cref="CountMatches"/> 计数语义一致），零分配。
	/// </summary>
	/// <param name="text">待搜索文本。</param>
	/// <returns>匹配区间枚举器。</returns>
	public MatchEnumerator AllMatches(ReadOnlySpan<char> text) => new(this, text);

	/// <summary>
	/// 匹配区间枚举器，用于遍历 <see cref="PinyinQuery.AllMatches"/> 的结果。
	/// </summary>
	public ref struct MatchEnumerator {
		private readonly PinyinQuery _q;
		private readonly ReadOnlySpan<char> _text;
		private int _index;
		private Range _current;

		internal MatchEnumerator(PinyinQuery q, ReadOnlySpan<char> text) {
			_q = q;
			_text = text;
			_index = 0;
			_current = default;
		}

		/// <summary>当前匹配区间（Start..End，End 不含；可用 text[Current] 零分配切片）。</summary>
		public readonly Range Current => _current;

		/// <summary>
		/// 返回自身，使 <see cref="MatchEnumerator"/> 支持 <c>foreach</c> 枚举（鸭子类型模式，零分配）。
		/// </summary>
		public MatchEnumerator GetEnumerator() => this;

		/// <summary>
		/// 前进到下一个匹配区间。
		/// </summary>
		/// <returns>存在下一个匹配时为 true。</returns>
		[SkipLocalsInit]
		public bool MoveNext() {
			var q = _q;
			var text = _text;
			if (text.IsEmpty || q._fastForwardChars is null) {
				return false;
			}

			ulong current = 0, acceptMask = q._acceptMask;
			int shift = q._shift, len = text.Length;
			var start = _index;

			ref var textRef = ref MemoryMarshal.GetReference(text);
			ref var charToClassRef = ref MemoryMarshal.GetArrayDataReference(q._map.CharToClass);
			ref var transRef = ref MemoryMarshal.GetArrayDataReference(q._transitions);

			Span<int> startPos = stackalloc int[64];
			Span<int> nextStart = stackalloc int[64];
			Span<uint> seen = stackalloc uint[64];
			seen.Clear(); // [SkipLocalsInit] 下必须显式清零
			var stamp = 0u;

			for (var i = start; i < len; i++) {
				if (current == 0) {
					var pos = text[i..].IndexOfAny(q._fastForwardChars);
					if (pos < 0) {
						return false;
					}

					i += pos;
				}

				var charCls = Unsafe.Add(ref charToClassRef, Unsafe.Add(ref textRef, i));
				ref var stateTransRef = ref Unsafe.Add(ref transRef, (nint)charCls << shift);
				var next = (ulong)stateTransRef;
				stamp++;

				var initBits = next;
				while (initBits != 0) {
					var t = BitOperations.TrailingZeroCount(initBits);
					initBits &= initBits - 1;
					seen[t] = stamp;
					nextStart[t] = i;
				}

				var bits = current & ~acceptMask;
				while (bits != 0) {
					var s = BitOperations.TrailingZeroCount(bits);
					bits &= bits - 1;
					var rowBits = (ulong)Unsafe.Add(ref stateTransRef, s) << s;
					var cand = startPos[s];
					var newBits = rowBits;
					while (newBits != 0) {
						var t = BitOperations.TrailingZeroCount(newBits);
						newBits &= newBits - 1;
						if (seen[t] != stamp) {
							seen[t] = stamp;
							nextStart[t] = cand;
						} else if (cand < nextStart[t]) {
							nextStart[t] = cand;
						}
					}

					next |= rowBits;
				}

				next = q.FilterExact(next, Unsafe.Add(ref textRef, i));

				if ((next & acceptMask) != 0) {
					var mStart = nextStart[q._searchLength];
					_current = new(mStart, i + 1);
					_index = i + 1;
					return true;
				}

				var tmpPos = startPos;
				startPos = nextStart;
				nextStart = tmpPos;
				current = next;
			}

			return false;
		}
	}

	/// <summary>判断文本是否以搜索串的拼音匹配结束。</summary>
	[SkipLocalsInit]
	public bool EndsWith(ReadOnlySpan<char> text) {
		if (text.IsEmpty || _fastForwardChars is null) {
			return false;
		}

		ulong current = 0, acceptMask = _acceptMask;
		int shift = _shift, len = text.Length, startIdx = len - _searchLength;
		if (startIdx < 0) {
			startIdx = 0;
		}

		ref var textRef = ref MemoryMarshal.GetReference(text);
		ref var charToClassRef = ref MemoryMarshal.GetArrayDataReference(_map.CharToClass);
		ref var transRef = ref MemoryMarshal.GetArrayDataReference(_transitions);

		for (var i = startIdx; i < len; i++) {
			if (current == 0) {
				var pos = text[i..].IndexOfAny(_fastForwardChars);
				if (pos < 0) {
					return false;
				}

				i += pos;
			}

			var charCls = Unsafe.Add(ref charToClassRef, Unsafe.Add(ref textRef, i));
			ref var stateTransRef = ref Unsafe.Add(ref transRef, (nint)charCls << shift);
			var next = (ulong)stateTransRef;
			var bits = current & ~acceptMask;
			while (bits != 0) {
				var s = BitOperations.TrailingZeroCount(bits);
				bits &= bits - 1;
				next |= (ulong)Unsafe.Add(ref stateTransRef, s) << s;
			}

			next = FilterExact(next, Unsafe.Add(ref textRef, i));

			if (i == len - 1) {
				return (next & acceptMask) != 0;
			}

			current = next;
		}

		return false;
	}

	/// <summary>判断文本是否以搜索串的拼音匹配开始。</summary>
	[SkipLocalsInit]
	public bool StartsWith(ReadOnlySpan<char> text) {
		if (text.IsEmpty) {
			return false;
		}

		ulong current = 1, acceptMask = _acceptMask;
		int shift = _shift, len = text.Length;

		ref var textRef = ref MemoryMarshal.GetReference(text);
		ref var charToClassRef = ref MemoryMarshal.GetArrayDataReference(_map.CharToClass);
		ref var transRef = ref MemoryMarshal.GetArrayDataReference(_transitions);

		for (var i = 0; i < len; i++) {
			var charCls = Unsafe.Add(ref charToClassRef, Unsafe.Add(ref textRef, i));
			ref var stateTransRef = ref Unsafe.Add(ref transRef, (nint)charCls << shift);
			ulong next = 0;
			var bits = current & ~acceptMask;
			while (bits != 0) {
				var s = BitOperations.TrailingZeroCount(bits);
				bits &= bits - 1;
				next |= (ulong)Unsafe.Add(ref stateTransRef, s) << s;
			}

			next = FilterExact(next, Unsafe.Add(ref textRef, i));

			if ((next & acceptMask) != 0) {
				return true;
			}

			if (next == 0) {
				return false;
			}

			current = next;
		}

		return false;
	}

	/// <summary>判断整个文本是否与搜索串完全匹配。</summary>
	[SkipLocalsInit]
	public bool IsMatch(ReadOnlySpan<char> text) {
		if (text.IsEmpty) {
			return false;
		}

		ulong current = 1, acceptMask = _acceptMask;
		int shift = _shift, len = text.Length;

		ref var textRef = ref MemoryMarshal.GetReference(text);
		ref var charToClassRef = ref MemoryMarshal.GetArrayDataReference(_map.CharToClass);
		ref var transRef = ref MemoryMarshal.GetArrayDataReference(_transitions);

		for (var i = 0; i < len; i++) {
			var charCls = Unsafe.Add(ref charToClassRef, Unsafe.Add(ref textRef, i));
			ref var stateTransRef = ref Unsafe.Add(ref transRef, (nint)charCls << shift);
			ulong next = 0;
			var bits = current & ~acceptMask;
			while (bits != 0) {
				var s = BitOperations.TrailingZeroCount(bits);
				bits &= bits - 1;
				next |= (ulong)Unsafe.Add(ref stateTransRef, s) << s;
			}

			next = FilterExact(next, Unsafe.Add(ref textRef, i));

			if (next == 0) {
				return false;
			}

			current = next;
		}

		return (current & acceptMask) != 0;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	static private bool IsPinyinChar(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '5' or 'ê' or 'Ê';

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	static private bool IsFuzzyEqual(PinyinSyllable searchSyl, PinyinSyllable textSyl, FuzzyConfig config) {
		var iniMatch = searchSyl.InitialIdx == textSyl.InitialIdx;
		if (!iniMatch && config.EnableFuzzyInitials) {
			var iniText = textSyl.Initial;
			var i1 = iniText switch {
				"zh" => "z",
				"z" => "zh",
				"ch" => "c",
				"c" => "ch",
				"sh" => "s",
				"s" => "sh",
				"n" => "l",
				"l" => "n",
				"f" => "h",
				"h" => "f",
				"r" => "l",
				_ => null
			};
			iniMatch = i1 != null && i1 == searchSyl.Initial;
		}

		if (!iniMatch) {
			return false;
		}

		var finMatch = searchSyl.FinalIdx == textSyl.FinalIdx;
		if (!finMatch && config.EnableFuzzyFinals) {
			var finText = textSyl.Final;
			var f1 = finText switch {
				"an" => "ang",
				"ang" => "an",
				"en" => "eng",
				"eng" => "en",
				"in" => "ing",
				"ing" => "in",
				"ian" => "iang",
				"iang" => "ian",
				"uan" => "uang",
				"uang" => "uan",
				_ => null
			};
			finMatch = f1 != null && f1 == searchSyl.Final;
		}

		return finMatch;
	}
}