using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Text.Tagging;

namespace For_the_Darkest_Dungeon.Error
{
	/// <summary>仅检查当前 Info 快照的语义；调用方限定 Info 类型并筛选所需标签范围。</summary>
	internal static class InfoSemanticRules
	{
		private static readonly HashSet<string> SkillHeaders = new HashSet<string>(StringComparer.Ordinal)
		{
			"combat_skill:", "skill:", "combat_move_skill:", "riposte_skill:"
		};

		// 弱键缓存允许整个快照与标签图一起回收；版本差异分别缓存。
		private sealed class CachedAnalysis
		{
			internal readonly Lazy<IReadOnlyList<ITagSpan<IErrorTag>>> Modern;
			internal readonly Lazy<IReadOnlyList<ITagSpan<IErrorTag>>> Legacy;
			internal CachedAnalysis(ITextSnapshot snapshot)
			{
				Modern = new Lazy<IReadOnlyList<ITagSpan<IErrorTag>>>(() => Analyze(snapshot, false));
				Legacy = new Lazy<IReadOnlyList<ITagSpan<IErrorTag>>>(() => Analyze(snapshot, true));
			}
		}
		private static readonly ConditionalWeakTable<ITextSnapshot, CachedAnalysis> Cache =
			new ConditionalWeakTable<ITextSnapshot, CachedAnalysis>();

		/// <summary>同一快照只分析一次；拖选或重复请求仅复用标签，调用方筛选请求范围。</summary>
		internal static IEnumerable<ITagSpan<IErrorTag>> Validate(ITextSnapshot snapshot)
		{
			if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
			var cached = Cache.GetValue(snapshot, key => new CachedAnalysis(key));
			return DarkestGameCompatibility.UseLegacyWin32 ? cached.Legacy.Value : cached.Modern.Value;
		}

		/// <summary>按完整快照的出现顺序合并对象，不读取外部文件。</summary>
		private static IReadOnlyList<ITagSpan<IErrorTag>> Analyze(ITextSnapshot snapshot, bool legacyWin32)
		{
			var records = DarkestStaticSyntax.GetRecords(snapshot).Select(r => new Record(r)).ToList();
			var result = new List<ITagSpan<IErrorTag>>();
			var emitted = new HashSet<string>(StringComparer.Ordinal);
			var modes = new HashSet<string>(StringComparer.Ordinal);
			var groups = new Dictionary<string, SkillGroup>(StringComparer.Ordinal);
			string moveId = null;
			bool hasModes = records.Any(r => r.Header == "mode:" && !string.IsNullOrEmpty(r.Value("id")));

			foreach (var record in records)
			{
				// 同一记录只读取末次字段，参数中的点字符串不在此重新切词。
				foreach (var duplicate in record.Fields.GroupBy(f => f.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
					Add(snapshot, result, emitted, duplicate.Last().Token, PredefinedErrorTypeNames.Warning,
						"INFO-SEM-KEYWORD", "同一 Header 重复关键字 ." + duplicate.Key + "；按末次出现的参数检查，不会像跨 Header 分行那样追加。");
				string id = record.Value("id");
				if (record.Header == "mode:" && !string.IsNullOrEmpty(id) && !modes.Add(id))
					Add(snapshot, result, emitted, record.Last("id").Token, PredefinedErrorTypeNames.Warning,
						"INFO-SEM-MODE", "重复定义同 ID 的 mode 不会合并战斗开始效果；请通过引用战斗开始时附魔以添加更多的战斗开始时效果。");
				if (!SkillHeaders.Contains(record.Header))
					continue;
				var validModes = record.Last("valid_modes");
				if (validModes != null)
				{
					var following = record.Fields.FirstOrDefault(f => f.Token.Start > validModes.Token.Start);
					if (following != null)
						Add(snapshot, result, emitted, following.Token, PredefinedErrorTypeNames.SyntaxError,
							"INFO-SEM-MODES-TAIL", ".valid_modes 必须放在本 Header 的末尾；后续字段参数可能被误读为模式。");
					var seen = new HashSet<string>(StringComparer.Ordinal);
					foreach (var argument in validModes.Arguments)
						if (!seen.Add(argument.Value))
							Add(snapshot, result, emitted, argument, PredefinedErrorTypeNames.SyntaxError,
								"INFO-SEM-MODES-DUP", "同一 Header 的 .valid_modes 重复模式 ID：" + argument.Value + "；可能重复读取对应模式差分。");
				}
				// 缺少 ID 的半成品交由语法层处理，避免不同未完成记录相互合并。
				if (string.IsNullOrEmpty(id))
					continue;
				bool combat = record.Header == "combat_skill:";
				bool move = record.Header == "combat_move_skill:";
				if (move)
				{
					if (moveId == null)
						moveId = id;
					else if (moveId != id)
						Add(snapshot, result, emitted, record.Last("id").Token, PredefinedErrorTypeNames.Warning,
							"INFO-SEM-MOVE-SLOT", "combat_move_skill 只有一个专槽；不同 ID 会混写同一对象，不能增加槽位或替换最初登记的 ID。");
				}
				string key = record.Header + "\0" + (move ? string.Empty : id);
				SkillGroup group;
				if (!groups.TryGetValue(key, out group))
				{
					group = new SkillGroup(record.Header, id);
					groups.Add(key, group);
				}
				var selected = new List<SkillState>();
				if (combat)
				{
					string levelText = record.Value("level");
					int level = 0;
					if (record.Last("level") != null && !int.TryParse(levelText, NumberStyles.Integer, CultureInfo.InvariantCulture, out level))
						continue;
					if (record.Last("level") == null || level < 0)
					{
						if (group.Levels.Count == 0)
							group.Levels.Add(0, new SkillState(record, 0));
						selected.AddRange(group.Levels.Values);
						if (record.Last("level") == null)
							group.Shared.Add(record);
					}
					else
					{
						SkillState state;
						if (!group.Levels.TryGetValue(level, out state))
						{
							foreach (var shared in group.Shared)
								Add(snapshot, result, emitted, shared.Last("id").Token, PredefinedErrorTypeNames.Warning,
									"INFO-SEM-SHARED-ORDER", "无等级共用行只作用于当时已创建的等级，不会追补后续新等级；请先建齐等级再写共用行（前置行并非完全无效）。");
							state = new SkillState(record, level);
							group.Levels.Add(level, state);
						}
						selected.Add(state);
					}
				}
				else
				{
					// 怪物普通技能、反击按 ID 复用；移动专槽不按 ID 或等级另建对象。
					if (group.Levels.Count == 0)
						group.Levels.Add(0, new SkillState(record, 0));
					selected.Add(group.Levels[0]);
				}
				foreach (var state in selected)
					Apply(snapshot, result, emitted, record, state, combat);
			}

			foreach (var group in groups.Values)
				foreach (var state in group.Levels.Values)
				{
					bool combat = group.Header == "combat_skill:";
					bool ordinary = state.Value("type") != "move" && state.First.Value("type") != "move";
					string context = group.Id + (combat ? "，等级 " + state.Level.ToString(CultureInfo.InvariantCulture) : string.Empty);
					if (ordinary && (combat || group.Header == "skill:"))
						foreach (var target in state.LateTargets)
							Add(snapshot, result, emitted, target, PredefinedErrorTypeNames.Warning,
								"INFO-SEM-FIRST-TARGET", "技能 " + context + " 首建时没有有效 .target，已置为自身目标；后续补非自身目标不能清除该标志。请在首次定义时填写目标。");
					if (!combat)
						continue;
					if (hasModes && state.Modes.Count == 0)
						Add(snapshot, result, emitted, state.First.Last("id").Token, PredefinedErrorTypeNames.Warning,
							"INFO-SEM-MISSING-MODES", "英雄已定义 mode，但普通技能 " + context + " 最终没有可用模式；请逐级或在等级建齐后的共用行声明 .valid_modes。");
					if (!ordinary)
						continue;
					if (!state.Friendly && string.Equals(state.Value("can_miss"), "false", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(state.Value("atk")))
						Add(snapshot, result, emitted, state.Scalars["can_miss"].Token, PredefinedErrorTypeNames.Warning,
							"INFO-SEM-ATTACK-ATK", "英雄普通进攻技能 " + context + " 虽然 .can_miss false，但最终未声明 .atk，仍无法命中；.atk 0 也属于已声明。");
					if (!legacyWin32 && !state.Friendly && state.StallReset != null)
						Add(snapshot, result, emitted, state.StallReset, PredefinedErrorTypeNames.Warning,
							"INFO-SEM-STALL-RESET", "本行省略 .is_stall_invalidating，前行显式值已按当前友方标志重置为 true；如需保持 false，请写在该技能对象最后命中的 Info 记录中（包括无等级共用行）。");
					if (state.Friendly)
						foreach (var stall in state.ExplicitStallTrue)
							Add(snapshot, result, emitted, stall, PredefinedErrorTypeNames.Suggestion,
								"INFO-SEM-FRIENDLY-STALL", "友方或自身技能 " + context + " 显式填写 .is_stall_invalidating true 仍不能阻止增援，该设置对此用途无效。");
				}
			return result.AsReadOnly();
		}

		/// <summary>标量覆盖、列表追加；目标的友方和首建自身标志不能被后行清除。</summary>
		private static void Apply(ITextSnapshot snapshot, List<ITagSpan<IErrorTag>> result, HashSet<string> emitted,
			Record record, SkillState state, bool combat)
		{
			foreach (var field in record.Fields.Where(f => ReferenceEquals(record.Last(f.Name), f)))
				state.Scalars[field.Name] = field;
			var target = record.Last("target");
			if (target != null)
			{
				string value = target.Arguments.Count == 0 ? null : target.Arguments[0].Value;
				if (state.SelfLocked && HasRanks(value) && !ReferenceEquals(record, state.First))
					state.LateTargets.Add(target.Token);
				if (value != null && value.Contains("@"))
					state.Friendly = true;
			}
			var validModes = record.Last("valid_modes");
			if (validModes != null)
				foreach (var argument in validModes.Arguments)
					state.Modes.Add(argument.Value);
			var healing = record.Last("damage_heal_base_class_ids");
			if (healing != null)
				foreach (var argument in healing.Arguments)
					if (!state.HealingClasses.Add(argument.Value))
						Add(snapshot, result, emitted, argument, PredefinedErrorTypeNames.Warning,
							"INFO-SEM-HEAL-DUP", "技能同一最终对象" + (combat ? "（等级 " + state.Level.ToString(CultureInfo.InvariantCulture) + "）" : string.Empty) +
							"重复 .damage_heal_base_class_ids：" + argument.Value + "；分行追加不去重，可能重复累计治疗量。");
			var stall = record.Last("is_stall_invalidating");
			// 英雄 Info 每条命中记录都重算默认值，而不是像普通标量一样省略保留。
			if (combat)
			{
				bool current = !state.Friendly;
				bool explicitValue;
				if (stall != null && bool.TryParse(record.Value("is_stall_invalidating"), out explicitValue))
				{
					current = explicitValue;
					state.StallReset = null;
				}
				else if (stall == null && state.EffectiveStall.HasValue && state.EffectiveStall.Value != current)
					state.StallReset = record.Last("id").Token;
				state.EffectiveStall = current;
			}
			if (stall != null && string.Equals(record.Value("is_stall_invalidating"), "true", StringComparison.OrdinalIgnoreCase))
				state.ExplicitStallTrue.Add(stall.Token);
		}

		private static bool HasRanks(string value)
		{
			return value != null && value.Any(c => c >= '1' && c <= '4');
		}

		/// <summary>按规则和位置去重，避免同一共用字段在多个等级产生重叠标签。</summary>
		private static void Add(ITextSnapshot snapshot, List<ITagSpan<IErrorTag>> result, HashSet<string> emitted,
			DarkestStaticToken token, string severity, string code, string message)
		{
			if (token.Start < 0 || token.Start >= snapshot.Length)
				return;
			string key = code + ":" + token.Start.ToString(CultureInfo.InvariantCulture);
			if (!emitted.Add(key))
				return;
			int length = Math.Min(Math.Max(1, token.Length), snapshot.Length - token.Start);
			result.Add(new TagSpan<IErrorTag>(new SnapshotSpan(snapshot, token.Start, length),
				new ErrorTag(severity, "[" + code + "] " + message)));
		}

		/// <summary>只依赖公开的记录和词元接口，保留引号参数与原始绝对位置。</summary>
		private sealed class Record
		{
			internal readonly string Header;
			internal readonly List<Field> Fields = new List<Field>();
			private readonly Dictionary<string, Field> last = new Dictionary<string, Field>(StringComparer.Ordinal);
			internal Record(DarkestStaticRecord record)
			{
				Header = record.Header;
				Field current = null;
				foreach (var token in record.Tokens)
				{
					if (token.IsKeyword && !token.IsQuoted)
					{
						current = new Field(token);
						Fields.Add(current);
						last[current.Name] = current;
					}
					else if (current != null)
						current.Arguments.Add(token);
				}
			}
			internal Field Last(string name)
			{
				Field field;
				return last.TryGetValue(name, out field) ? field : null;
			}
			internal string Value(string name)
			{
				var field = Last(name);
				return field == null || field.Arguments.Count == 0 ? null : field.Arguments[0].Value;
			}
		}

		private sealed class Field
		{
			internal readonly string Name;
			internal readonly DarkestStaticToken Token;
			internal readonly List<DarkestStaticToken> Arguments = new List<DarkestStaticToken>();
			internal Field(DarkestStaticToken token) { Token = token; Name = token.Value.TrimStart('.'); }
		}

		private sealed class SkillGroup
		{
			internal readonly string Header;
			internal readonly string Id;
			internal readonly Dictionary<int, SkillState> Levels = new Dictionary<int, SkillState>();
			internal readonly List<Record> Shared = new List<Record>();
			internal SkillGroup(string header, string id) { Header = header; Id = id; }
		}

		private sealed class SkillState
		{
			internal readonly Record First;
			internal readonly int Level;
			internal readonly bool SelfLocked;
			internal bool Friendly;
			internal bool? EffectiveStall;
			internal DarkestStaticToken StallReset;
			internal readonly Dictionary<string, Field> Scalars = new Dictionary<string, Field>(StringComparer.Ordinal);
			internal readonly HashSet<string> Modes = new HashSet<string>(StringComparer.Ordinal);
			internal readonly HashSet<string> HealingClasses = new HashSet<string>(StringComparer.Ordinal);
			internal readonly List<DarkestStaticToken> LateTargets = new List<DarkestStaticToken>();
			internal readonly List<DarkestStaticToken> ExplicitStallTrue = new List<DarkestStaticToken>();
			internal SkillState(Record first, int level)
			{
				First = first;
				Level = level;
				SelfLocked = !HasRanks(first.Value("target"));
				string target = first.Value("target");
				Friendly = SelfLocked || (target != null && target.Contains("@"));
			}
			internal string Value(string name)
			{
				Field field;
				return !Scalars.TryGetValue(name, out field) || field.Arguments.Count == 0 ? null : field.Arguments[0].Value;
			}
		}
	}
}

