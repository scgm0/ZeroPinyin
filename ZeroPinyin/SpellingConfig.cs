namespace ZeroPinyin;

/// <summary>
/// 拼写归一配置：ü 的方案写法与键盘写法的等价关系。
/// 《方案》里 ü 只出现在 n/l 后（nü/lüe），j/q/x/y 后与零声母写作 u（xue/ju/yue/yu）；
/// 键盘用 v 代替 ü（lv/nv/lve/nve），因此 xüe、jü、yüè 这类写法默认不接受。
/// </summary>
public sealed class SpellingConfig {
	/// <summary>
	/// 是否接受 j/q/x/y 后的 v 写法（xve = xue、jv = ju、yv = yu）。
	/// 默认关闭：该位置方案写作 u，v 属于「代替省略两点后的 u」；需要兼容输入法时开启（或直接用 <see cref="Lenient"/>）。
	/// </summary>
	public bool AcceptVForUmlautAfterJqxy { get; init; }

	/// <summary>
	/// 是否接受 l/n 后的 ue 写法（lue = lve、nue = nve）。
	/// 默认关闭：会与 lu+e、nu+e 的拆读混淆，仅部分输入法容错。
	/// </summary>
	public bool AcceptUeForUmlautAfterLn { get; init; }

	/// <summary>默认拼写配置：只认《方案》写法与「v 代替显式 ü」（xue/ju/nv/lve），不接受 xve/yv 与 lue/nue。</summary>
	public static SpellingConfig Default { get; } = new();

	/// <summary>宽松拼写配置：在默认基础上额外接受输入法的 j/q/x/y 后 v 写法（xve = xue、jv = ju、yv = yu）。</summary>
	public static SpellingConfig Lenient { get; } = new() { AcceptVForUmlautAfterJqxy = true };

	/// <summary>严格拼写配置：当前与 <see cref="Default"/> 相同（全部容错关闭），保留名称用于显式表达意图。</summary>
	public static SpellingConfig Strict { get; } = new();
}
