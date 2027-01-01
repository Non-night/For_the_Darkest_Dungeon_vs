using System;
using System.ComponentModel;
using System.Globalization;

namespace For_the_Darkest_Dungeon
{
	/// <summary>选择已经核实容量差异的游戏读取版本，不根据 VS 版本推断游戏版本。</summary>
	[TypeConverter(typeof(DarkestGameBuildConverter))]
	public enum DarkestGameBuild
	{
		Win64Build28385,
		LegacyWin32Build25869
	}

	internal sealed class DarkestGameBuildConverter : EnumConverter
	{
		public DarkestGameBuildConverter() : base(typeof(DarkestGameBuild)) { }

		public override object ConvertTo(ITypeDescriptorContext context, CultureInfo culture, object value, Type destinationType)
		{
			if (destinationType == typeof(string))
				return (DarkestGameBuild)value == DarkestGameBuild.LegacyWin32Build25869
					? "旧版 Win32（Build 25869）" : "新版 Win64（Build 28385）";
			return base.ConvertTo(context, culture, value, destinationType);
		}

		public override object ConvertFrom(ITypeDescriptorContext context, CultureInfo culture, object value)
		{
			if (value as string == "旧版 Win32（Build 25869）") return DarkestGameBuild.LegacyWin32Build25869;
			if (value as string == "新版 Win64（Build 28385）") return DarkestGameBuild.Win64Build28385;
			return base.ConvertFrom(context, culture, value);
		}
	}

	/// <summary>缓存设置页引用；后台诊断只读已加载选项，不能反复创建设置页。</summary>
	internal static class DarkestGameCompatibility
	{
		private static GeneralOptionsPage _options;
		internal static bool UseLegacyWin32 => _options?.TargetGameBuild == DarkestGameBuild.LegacyWin32Build25869;

		internal static void Register(GeneralOptionsPage options) => _options = options;
	}
}
