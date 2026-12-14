using System.Runtime.CompilerServices;

namespace ZeroPinyin;

/// <summary>拼音解析器：提供声母/韵母表与音节解析、声调符号规范化。</summary>
public static class PinyinParser {
	/// <summary>声母表（按解析优先级排序，多字符声母在前）。</summary>
	public static readonly string[] InitList = [
		"zh", "ch", "sh", "b", "p", "m", "f", "d", "t", "n", "l",
		"g", "k", "h", "j", "q", "x", "r", "z", "c", "s", "y", "w"
	];

	/// <summary>
	/// 韵母表（v 表示 ü 韵母，如 lv = lü）；j/q/x/y 后的 ü 按正词法写作 u（如 xue = xüe、ju = jü）。
	/// 表尾为叹词的成音节鼻音（如 嗯 n/ng、呣 m，跟在 h 后即 hng/hm）与 ê（如 欸、誒）。
	/// </summary>
	public static readonly string[] FinalList = [
		"a", "o", "e", "ai", "ei", "ao", "ou", "an", "en", "ang", "eng", "ong", "er",
		"i", "ia", "ie", "iao", "iu", "ian", "in", "iang", "ing", "iong",
		"u", "ua", "uo", "uai", "ui", "uan", "un", "uang", "ueng", "ue",
		"v", "ve", "van", "vn",
		"m", "n", "ng", "ê"
	];

	/// <summary>判断字符是否为 j/q/x/y（ü 在正词法中写作 u 的声母，忽略大小写）。</summary>
	/// <param name="c">待判断字符。</param>
	/// <returns>是 j/q/x/y 时为 true。</returns>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static bool IsUmlautInitial(char c) => c is 'j' or 'J' or 'q' or 'Q' or 'x' or 'X' or 'y' or 'Y';

	/// <summary>
	/// 判断字符是否需要经 <see cref="RemoveToneMarks"/> 规范化（带调元音、ü、成音节鼻音的带调形式、组合声调符）。
	/// 待归一字符均位于拉丁扩展区（U+00C0–U+1EFF），先按范围短路，纯 ASCII/汉字路径不必走比较链。
	/// 新增声调映射时必须同步本方法，否则搜索串将不会触发归一化。
	/// </summary>
	/// <param name="c">待判断字符。</param>
	/// <returns>需要规范化时为 true。</returns>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static bool IsNormalizableChar(char c) => c is >= '\u00C0' and <= '\u1EFF' && (CombiningTone(c) != 0 || c is
		'ü' or 'ǖ' or 'ǘ' or 'ǚ' or 'ǜ' or 'Ü' or 'Ǖ' or 'Ǘ' or 'Ǚ' or 'Ǜ' or
		'ā' or 'á' or 'ǎ' or 'à' or 'Ā' or 'Á' or 'Ǎ' or 'À' or
		'ē' or 'é' or 'ě' or 'è' or 'Ē' or 'É' or 'Ě' or 'È' or
		'ī' or 'í' or 'ǐ' or 'ì' or 'Ī' or 'Í' or 'Ǐ' or 'Ì' or
		'ō' or 'ó' or 'ǒ' or 'ò' or 'Ō' or 'Ó' or 'Ǒ' or 'Ò' or
		'ū' or 'ú' or 'ǔ' or 'ù' or 'Ū' or 'Ú' or 'Ǔ' or 'Ù' or
		'ḿ' or 'ń' or 'ň' or 'ǹ' or 'Ḿ' or 'Ń' or 'Ň' or 'Ǹ' or
		'ế' or 'ề' or 'ể' or 'ễ' or 'ệ' or 'Ế' or 'Ề' or 'Ể' or 'Ễ' or 'Ệ');

	/// <summary>组合声调符对应的声调（U+0300 重音符=4、U+0301 锐音符=2、U+0304 长音符=1、U+030C 抑扬符=3）。</summary>
	/// <param name="c">待判断字符。</param>
	/// <returns>声调（1–4）；非组合声调符时为 0。</returns>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static byte CombiningTone(char c) => c switch {
		'\u0304' => 1,
		'\u0301' => 2,
		'\u030C' => 3,
		'\u0300' => 4,
		_ => 0
	};

	/// <summary>
	/// 将带声调符号或 ü 的拼音字符串规范化为纯 ASCII 形式（声调转为尾部数字，ü 转为 v）。
	/// 例如："yáng" → "yang2"，"lüè" → "lve4"，"m̀" → "m4"。
	/// 组合声调符（如 U+0300、U+0304）只提取声调，不输出字符。
	/// 注意：本方法为单音节语义（数据解析按音节逐段调用）；多音节串仅保留最后一个音调数字，
	/// 搜索端多音节精确音调请使用数字音调形式（如 "yang2mao2"），多音节数据解析请用 <see cref="ParseSyllables(ReadOnlySpan{char}, Span{PinyinSyllable})"/>。
	/// </summary>
	/// <param name="input">输入拼音字符串。</param>
	/// <param name="buf">输出缓冲区，必须足够容纳规范化结果（最多 input 长度 + 1）。</param>
	/// <returns>规范化结果在 <paramref name="buf"/> 中的长度。</returns>
	public static int RemoveToneMarks(ReadOnlySpan<char> input, Span<char> buf) {
		int pos = 0, tone = 0;
		foreach (var c in input) {
			// 组合声调符不输出字符，只提取声调（如 m̀ = m + U+0300）
			if (CombiningTone(c) is var combiningTone and not 0) {
				tone = combiningTone;
				continue;
			}

			var (b, t) = MapToneChar(c);

			buf[pos++] = b;
			if (t != 0) {
				tone = t;
			}
		}

		if (tone > 0) {
			buf[pos++] = (char)('0' + tone);
		}

		return pos;
	}

	/// <summary>是否存在需要 <see cref="RemoveToneMarks(ReadOnlySpan{char}, Span{char})"/> 归一化的字符。</summary>
	internal static bool NeedsNormalization(ReadOnlySpan<char> input) {
		foreach (var c in input) {
			if (IsNormalizableChar(c)) {
				return true;
			}
		}

		return false;
	}

	/// <summary>带调字符到（无调字符, 声调）的映射；非带调字符原样返回。</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	static private (char Char, byte Tone) MapToneChar(char c) => c switch {
		'ā' => ('a', 1),
		'á' => ('a', 2),
		'ǎ' => ('a', 3),
		'à' => ('a', 4),
		'ē' => ('e', 1),
		'é' => ('e', 2),
		'ě' => ('e', 3),
		'è' => ('e', 4),
		'ī' => ('i', 1),
		'í' => ('i', 2),
		'ǐ' => ('i', 3),
		'ì' => ('i', 4),
		'ō' => ('o', 1),
		'ó' => ('o', 2),
		'ǒ' => ('o', 3),
		'ò' => ('o', 4),
		'ū' => ('u', 1),
		'ú' => ('u', 2),
		'ǔ' => ('u', 3),
		'ù' => ('u', 4),
		'ǖ' => ('v', 1),
		'ǘ' => ('v', 2),
		'ǚ' => ('v', 3),
		'ǜ' => ('v', 4),
		'ü' => ('v', 0),
		'ḿ' => ('m', 2), // 成音节鼻音的带调形式（嗯/呣/噷 等叹词）
		'ń' => ('n', 2),
		'ň' => ('n', 3),
		'ǹ' => ('n', 4),
		'ế' => ('ê', 2), // ê 的带调形式（欸/誒）
		'ề' => ('ê', 4),
		'ể' => ('ê', 3),
		'ệ' => ('ê', 4),
		'ễ' => ('ê', 0),
		// 大写带调形式（大小写不敏感）
		'Ā' => ('a', 1),
		'Á' => ('a', 2),
		'Ǎ' => ('a', 3),
		'À' => ('a', 4),
		'Ē' => ('e', 1),
		'É' => ('e', 2),
		'Ě' => ('e', 3),
		'È' => ('e', 4),
		'Ī' => ('i', 1),
		'Í' => ('i', 2),
		'Ǐ' => ('i', 3),
		'Ì' => ('i', 4),
		'Ō' => ('o', 1),
		'Ó' => ('o', 2),
		'Ǒ' => ('o', 3),
		'Ò' => ('o', 4),
		'Ū' => ('u', 1),
		'Ú' => ('u', 2),
		'Ǔ' => ('u', 3),
		'Ù' => ('u', 4),
		'Ǖ' => ('v', 1),
		'Ǘ' => ('v', 2),
		'Ǚ' => ('v', 3),
		'Ǜ' => ('v', 4),
		'Ü' => ('v', 0),
		'Ḿ' => ('m', 2),
		'Ń' => ('n', 2),
		'Ň' => ('n', 3),
		'Ǹ' => ('n', 4),
		'Ế' => ('ê', 2),
		'Ề' => ('ê', 4),
		'Ể' => ('ê', 3),
		'Ệ' => ('ê', 4),
		'Ễ' => ('ê', 0),
		_ => (c, 0)
	};

	/// <summary>拼写开关快照（避免在逐音节解析时反复解引用配置对象）。</summary>
	internal readonly record struct SpellingFlags(bool VForUmlautAfterJqxy, bool UeForUmlautAfterLn) {
		/// <summary>默认开关（v 只代替显式 ü，不接受 l/n 后的 ue 写法）。</summary>
		public static readonly SpellingFlags Default = new(false, false);

		/// <summary>从配置取开关快照，<paramref name="config"/> 为 null 时使用默认值。</summary>
		public static SpellingFlags From(SpellingConfig? config) => config is null
			? Default
			: new(config.AcceptVForUmlautAfterJqxy, config.AcceptUeForUmlautAfterLn);
	}

	/// <summary>
	/// 解析一个拼音字符串（如 "zhong1"、"lüè"、"xue"）为音节；解析失败返回 <see cref="PinyinSyllable.IsValid"/> 为 false 的默认值。
	/// 带调符号或显式 ü 先归一为 ASCII（ü 写作 v）；j/q/x/y 后的 v/ü 是否视同 u 见配置项
	/// <see cref="SpellingConfig.AcceptVForUmlautAfterJqxy"/>，l/n 后的 ue 是否视同 üe 见
	/// <see cref="SpellingConfig.AcceptUeForUmlautAfterLn"/>（默认均不接受）。
	/// </summary>
	/// <param name="input">拼音字符串（声母 + 韵母，可带尾部数字声调）。</param>
	/// <returns>解析结果。</returns>
	public static PinyinSyllable Parse(ReadOnlySpan<char> input) => Parse(input, null);

	/// <summary>
	/// 按指定的拼写归一配置解析一个拼音字符串（如 "zhong1"、"lüè"、"xue"）为音节；
	/// 解析失败返回 <see cref="PinyinSyllable.IsValid"/> 为 false 的默认值。
	/// </summary>
	/// <param name="input">拼音字符串（声母 + 韵母，可带尾部数字声调）。</param>
	/// <param name="spelling">拼写归一配置，为 null 时使用 <see cref="SpellingConfig.Default"/>。</param>
	/// <returns>解析结果。</returns>
	public static PinyinSyllable Parse(ReadOnlySpan<char> input, SpellingConfig? spelling) {
		if (input.IsEmpty) {
			return default;
		}

		// 带调或显式 ü 的写法（如 "lüè"、"xüe"）先归一为 ASCII
		if (input.Length <= 31 && NeedsNormalization(input)) {
			Span<char> buf = stackalloc char[32];
			var normLen = RemoveToneMarks(input, buf);
			return normLen == 0 ? default : ParsePlainSyllable(buf[..normLen], spelling);
		}

		return ParsePlainSyllable(input, spelling);
	}

	/// <summary>解析已归一化的无声调符号拼音串（可带尾部数字音调）。</summary>
	private static PinyinSyllable ParsePlainSyllable(ReadOnlySpan<char> body, SpellingConfig? spelling) {
		byte tone = 0;
		var toneLen = 0;

		if (body.Length > 1 && body[^1] is >= '1' and <= '5') {
			tone = (byte)(body[^1] - '0');
			toneLen = 1;
		}

		var (ini, fin) = ParsePlain(body[..^toneLen], SpellingFlags.From(spelling));
		return fin == 0 ? default : new(ini, fin, tone);
	}

	/// <summary>
	/// 解析可能由多个音节连写的拼音串（如 pinyin-data v0.16.0 中 瓲 "túnwǎ"、注音 ㄊㄨㄣˊㄨㄚ），
	/// 先归一化并把声调记到所修饰字符上，再按"最长音节优先"切分；仅当所有段都是有效音节且每段至多一个声调时成功。
	/// 连读按多个独立音节返回（不生成整读复合键：该读音已弃用，且键化会拉高初始化耗时）；单音节输入返回 1。
	/// </summary>
	/// <param name="input">原始拼音串（可含声调符号、ü、尾部数字声调）。</param>
	/// <param name="syllables">输出缓冲区，容量需不小于音节数（建议至少 16）。</param>
	/// <returns>音节数量；无法完整解析或缓冲区不足时为 0。</returns>
	public static int ParseSyllables(ReadOnlySpan<char> input, Span<PinyinSyllable> syllables) => ParseSyllables(input, syllables, null);

	/// <summary>
	/// 按指定的拼写归一配置解析可能由多个音节连写的拼音串，规则同 <see cref="ParseSyllables(ReadOnlySpan{char},Span{PinyinSyllable})"/>。
	/// </summary>
	/// <param name="input">原始拼音串（可含声调符号、ü、尾部数字声调）。</param>
	/// <param name="syllables">输出缓冲区，容量需不小于音节数（建议至少 16）。</param>
	/// <param name="spelling">拼写归一配置，为 null 时使用 <see cref="SpellingConfig.Default"/>。</param>
	/// <returns>音节数量；无法完整解析或缓冲区不足时为 0。</returns>
	public static int ParseSyllables(ReadOnlySpan<char> input, Span<PinyinSyllable> syllables, SpellingConfig? spelling) {
		Span<char> chars = stackalloc char[32];
		Span<byte> tones = stackalloc byte[32];

		var length = NormalizeWithTonePositions(input, chars, tones);
		if (length == 0) {
			return 0;
		}

		var count = 0;
		return TrySplit(chars[..length], tones[..length], 0, syllables, ref count, SpellingFlags.From(spelling)) ? count : 0;
	}

	/// <summary>归一化字符并把声调记录到所修饰的字符下标上（<paramref name="tones"/>[i] 为 chars[i] 的声调，0 表示无）。</summary>
	static private int NormalizeWithTonePositions(ReadOnlySpan<char> input, Span<char> chars, Span<byte> tones) {
		var pos = 0;
		foreach (var c in input) {
			if (CombiningTone(c) is var combiningTone and not 0) {
				if (pos == 0) {
					return 0;
				}

				tones[pos - 1] = combiningTone;
				continue;
			}

			if (c is >= '1' and <= '5') {
				if (pos == 0) {
					return 0;
				}

				tones[pos - 1] = (byte)(c - '0');
				continue;
			}

			if (pos >= chars.Length) {
				return 0;
			}

			var (b, t) = MapToneChar(c);
			chars[pos] = b;
			if (t != 0) {
				tones[pos] = t;
			}

			pos++;
		}

		return pos;
	}

	/// <summary>按最长音节优先递归切分，声调取段内所修饰字符的声调。</summary>
	static private bool TrySplit(ReadOnlySpan<char> chars, ReadOnlySpan<byte> tones, int start, Span<PinyinSyllable> syllables, ref int count, SpellingFlags flags) {
		if (start == chars.Length) {
			return true;
		}

		if (count >= syllables.Length) {
			return false;
		}

		var maxLen = Math.Min(7, chars.Length - start);
		for (var len = maxLen; len >= 1; len--) {
			byte tone = 0;
			var toneCount = 0;
			for (var i = start; i < start + len; i++) {
				if (tones[i] == 0) {
					continue;
				}

				tone = tones[i];
				toneCount++;
			}

			if (toneCount > 1) {
				continue;
			}

			var (ini, fin) = ParsePlain(chars.Slice(start, len), flags);
			if (fin == 0) {
				continue;
			}

			syllables[count++] = new(ini, fin, tone);
			if (TrySplit(chars, tones, start + len, syllables, ref count, flags)) {
				return true;
			}

			count--;
		}

		return false;
	}

	/// <summary>
	/// 把韵母归一为韵母表的写法（ü 在表中均写作 v）：j/q/x/y 后的 v 写作 u（xve → xue）；
	/// l/n 后的 ue 视作 üe（lue → lve，需开启配置）。无需归一时返回原 span，否则写入 <paramref name="buf"/>。
	/// </summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	static private ReadOnlySpan<char> CanonicalFinal(char ini0, ReadOnlySpan<char> fin, Span<char> buf, SpellingFlags flags) {
		if (fin.IsEmpty || fin.Length > buf.Length) {
			return fin;
		}

		// 输入法写法：j/q/x/y 后的 v → u（xve = xue）；l/n 后的 ue → ve（lue = lve）
		var umlautAsU = flags.VForUmlautAfterJqxy && fin[0] is 'v' or 'V' && IsUmlautInitial(ini0);
		var umlautAsVe = flags.UeForUmlautAfterLn && fin.Length == 2 && fin[0] is 'u' or 'U' && fin[1] is 'e' or 'E'
			&& ini0 is 'l' or 'L' or 'n' or 'N';

		if (!umlautAsU && !umlautAsVe) {
			return fin;
		}

		fin.CopyTo(buf);
		buf[0] = umlautAsU ? 'u' : 'v';
		return buf[..fin.Length];
	}

	/// <summary>解析无声调音节（声母 + 韵母），返回声母与韵母下标（韵母为 0 表示失败）。</summary>
	static private (byte Ini, byte Fin) ParsePlain(ReadOnlySpan<char> syl, SpellingFlags flags) {
		Span<char> buffer = stackalloc char[8];

		for (var i = 0; i < InitList.Length; i++) {
			var ini = InitList[i];
			if (!syl.StartsWith(ini, StringComparison.OrdinalIgnoreCase)) {
				continue;
			}

			// ü 写法归一：j/q/x/y 后的 v → u，l/n 后的 ue → ve（均需配置开启）
			var finalSpan = CanonicalFinal(ini[0], syl[ini.Length..], buffer, flags);
			for (var j = 0; j < FinalList.Length; j++) {
				if (finalSpan.Equals(FinalList[j], StringComparison.OrdinalIgnoreCase)) {
					return ((byte)(i + 1), (byte)(j + 1));
				}
			}

			break;
		}

		for (var j = 0; j < FinalList.Length; j++) {
			if (syl.Equals(FinalList[j], StringComparison.OrdinalIgnoreCase)) {
				return (0, (byte)(j + 1));
			}
		}

		return (0, 0);
	}
}
