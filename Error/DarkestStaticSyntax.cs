using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Text.Tagging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace For_the_Darkest_Dungeon.Error
{
	/// <summary>保留源位置的词元；引号和注释内部不会被误判为关键字。</summary>
	internal sealed class DarkestStaticToken
	{
		internal string Value { get; set; }
		internal int Start { get; set; }
		internal int Length { get; set; }
		internal bool IsQuoted { get; set; }
		internal bool IsKeyword { get; set; }
	}

	/// <summary>一个 Header 及其全部续行，不能以物理换行重置读取预算。</summary>
	internal sealed class DarkestStaticRecord
	{
		internal string Header { get; set; }
		internal int Start { get; set; }
		internal int End { get; set; }
		internal string Text { get; set; }
		internal IReadOnlyList<DarkestStaticToken> Tokens { get; set; }

		internal IReadOnlyList<DarkestStaticToken> GetArguments(string keyword)
		{
			int index = -1;
			for (int i = 0; i < Tokens.Count; i++)
				if (Tokens[i].IsKeyword && Tokens[i].Value == keyword) index = i;
			var result = new List<DarkestStaticToken>();
			for (int i = index + 1; index >= 0 && i < Tokens.Count && !Tokens[i].IsKeyword; i++)
				result.Add(Tokens[i]);
			return result;
		}

		internal string GetValue(string keyword) => GetArguments(keyword).FirstOrDefault()?.Value;
	}

	/// <summary>以快照弱引用缓存词法结果，选区变化不重新扫描整个文件。</summary>
	internal static class DarkestStaticSyntax
	{
		private sealed class ParsedSnapshot
		{
			internal string Code;
			internal bool[] Comments;
			internal IReadOnlyList<DarkestStaticRecord> Records;
			internal readonly object Gate = new object();
			internal List<ITagSpan<IErrorTag>> InfoLengths;
			internal List<ITagSpan<IErrorTag>> EffectLengths;
		}

		private static readonly ConditionalWeakTable<ITextSnapshot, ParsedSnapshot> Cache =
			new ConditionalWeakTable<ITextSnapshot, ParsedSnapshot>();
		private static readonly Regex Keyword = new Regex(@"^\.[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);
		private static readonly Regex Header = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*:$", RegexOptions.Compiled);

		internal static bool IsSkillHeader(string header) => header == "combat_skill:" ||
			header == "combat_move_skill:" || header == "skill:" || header == "riposte_skill:";

		internal static IReadOnlyList<DarkestStaticRecord> GetRecords(ITextSnapshot snapshot) => Cache.GetValue(snapshot, Parse).Records;

		/// <summary>二分定位所属记录，避免逐个参数回扫全部 Header。</summary>
		internal static DarkestStaticRecord FindRecordAt(ITextSnapshot snapshot, int position)
		{
			var records = GetRecords(snapshot);
			int low = 0, high = records.Count - 1;
			while (low <= high)
			{
				int middle = low + (high - low) / 2;
				var record = records[middle];
				if (position < record.Start) high = middle - 1;
				else if (position >= record.End) low = middle + 1;
				else return record;
			}
			return null;
		}

		internal static string GetCodeText(ITextSnapshot snapshot, int start, int length) =>
			Cache.GetValue(snapshot, Parse).Code.Substring(start, length);

		private static ParsedSnapshot Parse(ITextSnapshot snapshot)
		{
			string text = snapshot.GetText();
			char[] code = text.ToCharArray();
			bool[] comments = new bool[text.Length];
			bool quoted = false;
			for (int i = 0; i < text.Length; i++)
			{
				if (text[i] == '\r' || text[i] == '\n') { quoted = false; continue; }
				if (text[i] == '"') { quoted = !quoted; continue; }
				if (quoted || text[i] != '/' || i + 1 >= text.Length) continue;
				int end = i;
				if (text[i + 1] == '/')
				{
					end = i + 2;
					while (end < text.Length && text[end] != '\r' && text[end] != '\n') end++;
				}
				else if (text[i + 1] == '*')
				{
					int close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
					end = close < 0 ? text.Length : close + 2;
				}
				if (end == i) continue;
				for (int j = i; j < end; j++)
				{
					// 注释保留源偏移；预算排除注释字符，但保留换行。
					if (text[j] != '\r' && text[j] != '\n') { code[j] = ' '; comments[j] = true; }
				}
				i = end - 1;
			}
			string masked = new string(code);
			var records = new List<DarkestStaticRecord>();
			var tokens = new List<DarkestStaticToken>();
			DarkestStaticRecord current = null;
			for (int i = 0; i < masked.Length;)
			{
				if (char.IsWhiteSpace(masked[i])) { i++; continue; }
				int start = i;
				bool isQuoted = masked[i] == '"';
				string value;
				if (isQuoted)
				{
					i++;
					int inner = i;
					while (i < masked.Length && masked[i] != '"' && masked[i] != '\r' && masked[i] != '\n') i++;
					value = masked.Substring(inner, i - inner);
					if (i < masked.Length && masked[i] == '"') i++;
				}
				else
				{
					while (i < masked.Length && !char.IsWhiteSpace(masked[i]) && masked[i] != '"') i++;
					value = masked.Substring(start, i - start);
				}
				if (!isQuoted && Header.IsMatch(value))
				{
					if (current != null)
					{
						current.End = start;
						current.Text = masked.Substring(current.Start, current.End - current.Start);
						current.Tokens = tokens.AsReadOnly();
					}
					current = new DarkestStaticRecord { Header = value, Start = start };
					records.Add(current);
					tokens = new List<DarkestStaticToken>();
				}
				else if (current != null)
					tokens.Add(new DarkestStaticToken { Value = value, Start = start, Length = i - start,
						IsQuoted = isQuoted, IsKeyword = !isQuoted && Keyword.IsMatch(value) });
			}
			if (current != null)
			{
				current.End = masked.Length;
				current.Text = masked.Substring(current.Start);
				current.Tokens = tokens.AsReadOnly();
			}
			return new ParsedSnapshot { Code = masked, Comments = comments, Records = records.AsReadOnly() };
		}

		internal static IEnumerable<ITagSpan<IErrorTag>> ValidateRecordLengths(ITextSnapshot snapshot, bool info)
		{
			// 旧 Win32 读取预算尚未逐路径核实，不将新版预算冒充旧版规则。
			if (DarkestGameCompatibility.UseLegacyWin32) return Enumerable.Empty<ITagSpan<IErrorTag>>();
			ParsedSnapshot parsed = Cache.GetValue(snapshot, Parse);
			lock (parsed.Gate)
			{
				var cached = info ? parsed.InfoLengths : parsed.EffectLengths;
				if (cached != null) return cached;
				cached = new List<ITagSpan<IErrorTag>>();
				foreach (var record in parsed.Records)
				{
					int limit = info && IsSkillHeader(record.Header) ? 511 : 1023;
					var effective = new StringBuilder(record.End - record.Start);
					for (int i = record.Start; i < record.End; i++)
						if (!parsed.Comments[i]) effective.Append(parsed.Code[i]);
					int count = Encoding.UTF8.GetByteCount(effective.ToString());
					if (count < limit) continue;
					string message = $"{record.Header} 记录去注释后的 UTF-8 长度为 {count} 字节，{(count == limit ? "已达到" : "超过")} {limit} 字节读取预算；请缩短内容或另起同类 Header 分行定义，单纯换行续写不能重置预算。";
					cached.Add(new TagSpan<IErrorTag>(new SnapshotSpan(snapshot, record.Start, record.Header.Length),
						new ErrorTag(count > limit ? PredefinedErrorTypeNames.SyntaxError : PredefinedErrorTypeNames.Warning, message)));
				}
				if (info) parsed.InfoLengths = cached; else parsed.EffectLengths = cached;
				return cached;
			}
		}
	}
}
