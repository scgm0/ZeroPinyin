using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ZeroPinyin;

/// <summary>汉字到拼音音节集合的映射表（字符 → 音节组合类），由拼音数据构建。</summary>
public sealed class HanziPinyinMap {
	/// <summary>字符到音节组合类的映射（65536 项，0 表示无拼音）。</summary>
	public readonly ushort[] CharToClass = new ushort[65536];
	/// <summary>所有音节的扁平存储（按类区间组织）。</summary>
	public readonly PinyinSyllable[] FlatSyllables;
	/// <summary>每类的音节区间（前 256 项为 ASCII 字符类）。</summary>
	public readonly PinyinRange[] ClassRanges;
	/// <summary>音节组合类的总数。</summary>
	public readonly int ClassCount;

	/// <summary>每类的字符区间起点（长度为 ClassCount + 1，末项为字符总数）。</summary>
	public readonly int[] ClassCharOffsets;

	/// <summary>按类分组的字符（升序），配合 <see cref="ClassCharOffsets"/> 按类取字符。</summary>
	public readonly char[] ClassChars;

	/// <summary>构建本映射表时使用的拼写归一配置（决定数据里 ü 的哪些写法被接受）。</summary>
	public readonly SpellingConfig Spelling;

	/// <summary>内置拼音数据（pinyin-data，约 4.4 万汉字）。</summary>
	public static string DefaultPinyinData {
		get {
			if (field is not null) {
				return field;
			}

			using var stream = typeof(HanziPinyinMap).Assembly.GetManifestResourceStream("ZeroPinyin.pinyin.txt")
				?? throw new InvalidOperationException("未找到嵌入式资源pinyin.txt");
			using var reader = new StreamReader(stream);
			return field = reader.ReadToEnd();
		}
	}
	/// <summary>使用内置拼音数据构建的默认映射表（单例）。</summary>
	public static HanziPinyinMap Default { get; } = new(DefaultPinyinData);

	[InlineArray(16)]
	private struct SyllableBuffer {
		private PinyinSyllable _element0;
	}

	[StructLayout(LayoutKind.Sequential, Pack = 1)]
	private record struct SyllableSignature {
		public SyllableBuffer Syllables;
		public byte Count;

		public void Add(PinyinSyllable s) => Syllables[Count++] = s;

		public bool Equals(SyllableSignature other) {
			if (Count != other.Count) {
				return false;
			}

			for (var i = 0; i < Count; i++) {
				if (Syllables[i] != other.Syllables[i]) {
					return false;
				}
			}

			return true;
		}

		public override int GetHashCode() {
			uint hash = 0x811C9DC5;
			hash = (hash ^ (uint)Count) * 0x01000193;
			for (var i = 0; i < Count; i++) {
				var s = Syllables[i];
				hash = (hash ^ s.InitialIdx) * 0x01000193;
				hash = (hash ^ s.FinalIdx) * 0x01000193;
				hash = (hash ^ s.Tone) * 0x01000193;
			}

			return (int)hash;
		}
	}

	/// <summary>
	/// 从拼音数据文本构建映射表，拼写按 <see cref="SpellingConfig.Default"/> 归一。
	/// 每行格式："U+4E2D: zhong1,zhong4" 或 "U+4E2D: zhōng,zhòng"（支持声调符号与 ü）。
	/// </summary>
	/// <param name="text">拼音数据文本。</param>
	public HanziPinyinMap(ReadOnlySpan<char> text) : this(text, null) { }

	/// <summary>
	/// 从拼音数据文本构建映射表，按指定的拼写归一配置决定 ü 的哪些写法可接受。
	/// 每行格式："U+4E2D: zhong1,zhong4" 或 "U+4E2D: zhōng,zhòng"（支持声调符号与 ü）。
	/// 注意：数据里的字面 v/ue 写法（xve、jv、lue、nue）是否归一为方案写法（xue、ju、lve、nve）由本配置决定；
	/// 显式 ü 一律写作 v。应与 <see cref="PinyinMatcher"/> 的 <see cref="PinyinConfig.Spelling"/> 保持一致
	/// （直接使用 <c>new PinyinMatcher(数据, 配置)</c> 可自动保持一致）。
	/// </summary>
	/// <param name="text">拼音数据文本。</param>
	/// <param name="spelling">拼写归一配置，为 null 时使用 <see cref="SpellingConfig.Default"/>。</param>
	public HanziPinyinMap(ReadOnlySpan<char> text, SpellingConfig? spelling) {
		Spelling = spelling ?? SpellingConfig.Default;
		var lineCount = text.Count('\n');
		if (lineCount == 0 && text.Length > 0) {
			lineCount = text.Count('\r');
		}

		lineCount += 1;

		var estimatedUniqueClasses = lineCount / 4 + 256;
		var uniqueSets = new Dictionary<SyllableSignature, ushort>(estimatedUniqueClasses);
		var classRangesList = new List<PinyinRange>(estimatedUniqueClasses + 256);
		var allSyllablesList = new List<PinyinSyllable>(estimatedUniqueClasses * 2);

		for (var i = 0; i < 256; i++) classRangesList.Add(new(0, 0));

		Span<char> sharedBuf = stackalloc char[32];
		var tempSyls = new PinyinSyllable[16];
		Span<PinyinSyllable> parts = stackalloc PinyinSyllable[16];

		foreach (var rawLine in text.EnumerateLines()) {
			var line = rawLine.Trim();
			if (line.IsEmpty || line[0] == '#') {
				continue;
			}

			var commentIdx = line.IndexOf('#');
			if (commentIdx >= 0) {
				line = line[..commentIdx].Trim();
			}

			var colonIdx = line.IndexOf(':');
			if (colonIdx < 0) {
				continue;
			}

			var codePart = line[..colonIdx].Trim();
			if (codePart.Length != 6 || !codePart.StartsWith("U+", StringComparison.OrdinalIgnoreCase)) {
				continue;
			}

			if (!int.TryParse(codePart[2..], NumberStyles.HexNumber, null, out var cp)) {
				continue;
			}

			if (cp is < 0 or > 0xFFFF) {
				continue;
			}

			var sylCount = 0;
			var remaining = line[(colonIdx + 1)..].Trim();
			while (remaining.Length > 0) {
				var idx = remaining.IndexOf(',');
				var seg = idx < 0 ? remaining : remaining[..idx];
				remaining = idx < 0 ? default : remaining[(idx + 1)..];
				seg = seg.Trim();

				if (seg.IsEmpty || seg.Length > 31) {
					continue;
				}

				// 快路径：绝大多数字读音是单音节
				var normLen = PinyinParser.RemoveToneMarks(seg, sharedBuf);
				var syl = PinyinParser.Parse(sharedBuf[..normLen], Spelling);
				if (syl.IsValid) {
					if (sylCount < 16 && !tempSyls.AsSpan(0, sylCount).Contains(syl)) {
						tempSyls[sylCount++] = syl;
					}

					continue;
				}

				// 兜底：多音节连读（如 pinyin-data v0.16.0 中 珲 túnwǎ = ㄊㄨㄣˊㄨㄚ）按音节拆开，
				// 逐音节声调各自保留；连续发音本身不再单独成键（已弃用，键化会拉高初始化耗时）
				var partCount = PinyinParser.ParseSyllables(seg, parts, Spelling);
				for (var p = 0; p < partCount; p++) {
					var part = parts[p];
					if (sylCount < 16 && !tempSyls.AsSpan(0, sylCount).Contains(part)) {
						tempSyls[sylCount++] = part;
					}
				}
			}

			if (sylCount == 0) {
				continue;
			}

			var activeSpan = tempSyls.AsSpan(0, sylCount);
			activeSpan.Sort();

			var sig = new SyllableSignature();
			foreach (var s in activeSpan) sig.Add(s);

			if (!uniqueSets.TryGetValue(sig, out var classId)) {
				if (classRangesList.Count > ushort.MaxValue) {
					throw new InvalidOperationException("音节组合类超过 65535 个（CharToClass 为 ushort），请精简拼音数据。");
				}

				classId = (ushort)classRangesList.Count;
				var offset = allSyllablesList.Count;
				foreach (var s in activeSpan) allSyllablesList.Add(s);
				classRangesList.Add(new(offset, sylCount));
				uniqueSets[sig] = classId;
			}

			CharToClass[cp] = classId;
		}

		// 回填 ASCII 自匹配类；数据里已指定拼音的码位（含 Latin-1 非字母）不被覆盖
		for (var i = 0; i < 256; i++) {
			if (CharToClass[i] != 0) {
				continue;
			}

			var c = (char)i;
			CharToClass[i] = char.IsAsciiLetter(c) ? char.ToLowerInvariant(c) : (ushort)i;
		}

		FlatSyllables = [.. allSyllablesList];
		ClassRanges = [.. classRangesList];
		ClassCount = classRangesList.Count;

		// 按类分组字符（计数排序）：供查询编译时按类直接取字符，避免每次编译都扫描 65536 个码位
		var classCharCounts = new int[ClassCount];
		for (var i = 0; i < 65536; i++) {
			var cls = CharToClass[i];
			if (cls != 0) {
				classCharCounts[cls]++;
			}
		}

		var offsets = new int[ClassCount + 1];
		for (var cls = 0; cls < ClassCount; cls++) {
			offsets[cls + 1] = offsets[cls] + classCharCounts[cls];
		}

		ClassChars = GC.AllocateUninitializedArray<char>(offsets[ClassCount]); // 每槽都会被填满，免清零
		for (var cls = 0; cls < ClassCount; cls++) {
			classCharCounts[cls] = offsets[cls]; // 复用计数数组作填充游标
		}

		for (var i = 0; i < 65536; i++) {
			var cls = CharToClass[i];
			if (cls != 0) {
				ClassChars[classCharCounts[cls]++] = (char)i;
			}
		}

		ClassCharOffsets = offsets;
	}
}
