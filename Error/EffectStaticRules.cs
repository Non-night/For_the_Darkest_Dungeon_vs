using For_the_Darkest_Dungeon.DefinitionDarkest;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.Text;

namespace For_the_Darkest_Dungeon.Error
{
    // 仅处理当前文本中的 Effect，不读取跨文件索引，也不修改用户代码。
    internal static class EffectStaticRules
    {
        // 同一快照的诊断只计算一次；版本切换使用独立结果，不阻碍旧快照回收。
        private sealed class CachedAnalysis
        {
            internal readonly Lazy<IReadOnlyList<Diagnostic>> Modern;
            internal readonly Lazy<IReadOnlyList<Diagnostic>> Legacy;

            internal CachedAnalysis(ITextSnapshot snapshot)
            {
                Modern = new Lazy<IReadOnlyList<Diagnostic>>(() => AnalyzeCore(snapshot, false).ToList().AsReadOnly());
                Legacy = new Lazy<IReadOnlyList<Diagnostic>>(() => AnalyzeCore(snapshot, true).ToList().AsReadOnly());
            }
        }

        private static readonly ConditionalWeakTable<ITextSnapshot, CachedAnalysis> Cache =
            new ConditionalWeakTable<ITextSnapshot, CachedAnalysis>();

        internal sealed class Diagnostic
        {
            internal int Start;
            internal int Length;
            internal bool Warning;
            internal string Message;
        }

        private sealed class Field
        {
            internal string Name;
            internal int Start;
            internal readonly List<string> Values = new List<string>();
            internal string Value => Values.FirstOrDefault();
        }

        private sealed class Record
        {
            internal readonly List<Field> Fields = new List<Field>();
            internal Field Last(string name) => Fields.LastOrDefault(f => f.Name == name);
        }

        private static readonly string[] DotPriority =
        {
            ".dotPoison", ".dotBleed", ".dotBurn", ".dotStress", ".dotShuffle", ".dotHpHeal"
        };

        // 复用主线缓存的记录与词元，避免注释、Header 边界和预算口径分叉。
        private static IEnumerable<Record> Parse(ITextSnapshot snapshot)
        {
            foreach (var source in DarkestStaticSyntax.GetRecords(snapshot))
            {
                if (!source.Header.Equals("effect:", StringComparison.OrdinalIgnoreCase)) continue;
                var record = new Record();
                Field field = null;
                foreach (var token in source.Tokens)
                {
                    if (token.IsKeyword)
                    {
                        field = new Field { Name = token.Value, Start = token.Start };
                        record.Fields.Add(field);
                    }
                    else if (field != null) field.Values.Add(token.Value);
                }
                yield return record;
            }
        }

        private static bool Nonempty(Field field) => !string.IsNullOrWhiteSpace(field?.Value);

        private static bool Number(Field field, out double value)
        {
            return double.TryParse(field?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static Diagnostic Report(Field field, string message, bool warning = false)
        {
            return new Diagnostic { Start = field.Start, Length = field.Name.Length, Message = message, Warning = warning };
        }

        internal static IEnumerable<Diagnostic> Analyze(ITextSnapshot snapshot, bool legacyWin32)
        {
            var cached = Cache.GetValue(snapshot, key => new CachedAnalysis(key));
            return legacyWin32 ? cached.Legacy.Value : cached.Modern.Value;
        }

        private static IEnumerable<Diagnostic> AnalyzeCore(ITextSnapshot snapshot, bool legacyWin32)
        {
            foreach (var record in Parse(snapshot))
            {
                var instant = record.Last(".skill_instant");
                bool isInstant = Nonempty(record.Last(".keyStatus")) || Nonempty(record.Last(".monsterType"));
                if (instant != null && bool.TryParse(instant.Value, out bool explicitInstant)) isInstant = explicitInstant;
                var target = record.Last(".target");
                if (isInstant && target != null &&
                    (target.Value == "target" || target.Value == "target_enemy_group" || target.Value == "target_enemy_rank"))
                {
                    yield return Report(target, "最终有效标志为即时的 Effect 使用了危险目标 " + target.Value +
                        "；技能点选或 AI 选技时初始目标可能为空，有读空崩溃风险，并非所有调用场合都必崩。");
                }

                var itemType = record.Last(".use_item_type");
                var itemId = record.Last(".use_item_id");
                if ((itemType != null || itemId != null) && (!Nonempty(itemType) || !Nonempty(itemId)))
                    yield return Report(itemType ?? itemId, "虚拟道具调用要求同一 Effect 的 .use_item_type 与 .use_item_id 双向配对，且最终值均非空。");

                var buffType = record.Last(".buff_type");
                var buffSubType = record.Last(".buff_sub_type");
                if (Nonempty(buffType))
                {
                    if (!Nonempty(record.Last(".buff_amount")))
                        yield return Report(buffType, "buff必须有数值");
                    if (DarkestEffectsData.MustHaveSubBuffTypes.Contains(buffType.Value) && !Nonempty(buffSubType))
                        yield return Report(buffType, buffType.Value + "类型的buff必须声明非空buff_sub_type");
                    // 必填与枚举映射是独立校验，不能用互斥分支跳过映射。
                    if (Nonempty(buffSubType) && DarkestEffectsData.BuffTypeToSubTypesMap.ContainsKey(buffType.Value))
                    {
                        if (!DarkestEffectsData.BuffTypeToSubTypesMap[buffType.Value].Contains(buffSubType.Value))
                            yield return Report(buffSubType, buffSubType.Value + "不属于" + buffType.Value);
                    }
                    else if (Nonempty(buffSubType) && !DarkestEffectsData.SubFreeBuffTypes.Contains(buffType.Value) &&
                        !DarkestEffectsData.MustHaveSubBuffTypes.Contains(buffType.Value))
                        yield return Report(buffSubType, buffType.Value + " buff类型没有buff_sub_type");
                }

                var combat = record.Last(".combat_stat_buff");
                var riposte = record.Last(".riposte");
                bool combatEnabled = Number(combat, out double combatValue) && combatValue > 0;
                bool riposteEnabled = Number(riposte, out double riposteValue) && riposteValue > 0;
                var payloads = new List<Field>();
                var ids = record.Last(".buff_ids");
                if (ids != null && ids.Values.Any(v => !string.IsNullOrWhiteSpace(v))) payloads.Add(ids);
                if (Nonempty(buffType) && DarkestEffectsData.KeywordToValuesMap[".buff_type"].Contains(buffType.Value)) payloads.Add(buffType);
                if (combatEnabled) payloads.Add(combat);
                if (riposteEnabled) payloads.Add(riposte);
                if (payloads.Count > 1)
                    yield return Report(payloads[1], "同一 Effect 混写 Buff 载荷；建表优先级为 .buff_ids > .buff_type > 战斗属性或反击，并非同时叠加。请拆分有独立施加需求的载荷。", true);
                if (combatValue == 1 && riposteValue == 1)
                    yield return Report(riposte, ".riposte 1 与 .combat_stat_buff 1 是明确冲突组合，会产生加载错误；最终生效结果未知，请勿混写。");

                foreach (var broken in record.Fields.Where(f => f.Name == ".riposte_on_miss_chance_multiply"))
                    yield return Report(broken, ".riposte_on_miss_chance_multiply 全名无法匹配，字段失效。可改用独立 .buff_type combat_stat_multiply / .buff_sub_type riposte_on_miss_chance / .buff_amount，或引用完整 Buff。注意：.riposte 1 还承担定义 Buff 源的意义，同时设置 bsrc_riposte；替代写法若需保持原反击来源，应在调用 Effect 上按需显式写 .buff_source_type bsrc_riposte（完整 Buff 同样由调用 Effect 覆源）。不会自动修改代码。");

                var dots = DotPriority.Select(record.Last).Where(f => Number(f, out double value) && value != 0).ToList();
                foreach (var dot in dots.Skip(1))
                    yield return Report(dot, "同一 Effect 块的非零原生 DOT 互斥，仅最高优先级项生成；腐蚀 > 流血 > 燃烧 > 恐惧 > 延迟扰乱 > 愈合，与书写顺序无关。当前优先项：" + dots[0].Name + "。");

                if (legacyWin32)
                {
                    var heal = record.Last(".heal");
                    var stress = record.Last(".healstress");
                    if (heal != null && stress != null && heal.Start < stress.Start)
                        yield return Report(heal, "旧 Win32 兼容模式：.heal 写在 .healstress 前时不生效。");
                }
                foreach (var diagnostic in ValidateCandidates(record, ".summon_monsters", ".summon_chances", 4)) yield return diagnostic;
                foreach (var diagnostic in ValidateCandidates(record, ".set_monster_class_ids", ".set_monster_class_chances", 8)) yield return diagnostic;
            }
        }

        // 两组候选按槽关联；相对权重不校验合计等于一。
        private static IEnumerable<Diagnostic> ValidateCandidates(Record record, string namesKey, string weightsKey, int limit)
        {
            var names = record.Last(namesKey);
            var weights = record.Last(weightsKey);
            if (names == null && weights == null) yield break;
            if (names == null || weights == null || names.Values.Count != weights.Values.Count || names.Values.Count == 0)
                yield return Report(names ?? weights, namesKey + " 与 " + weightsKey + " 要按候选槽对应且非空；当前列表缺失或项数不一致，可能在缺失槽截断。", true);
            if (names != null && names.Values.Count > limit)
                yield return Report(names, namesKey + " 候选最多 " + limit + " 项，超出槽位的后项不会作为有效候选。", true);
            if (weights != null && weights.Values.Count > limit)
                yield return Report(weights, weightsKey + " 权重最多 " + limit + " 项。", true);
            if (names == null) yield break;
            for (int i = 0; i < Math.Min(names.Values.Count, limit); i++)
            {
                string name = names.Values[i];
                bool badName = string.IsNullOrWhiteSpace(name) || name.StartsWith(".", StringComparison.Ordinal);
                bool badWeight = weights != null && i < weights.Values.Count &&
                    double.TryParse(weights.Values[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double weight) &&
                    !double.IsNaN(weight) && weight <= 0;
                if (badName || badWeight)
                {
                    yield return Report(badName ? names : weights, namesKey + " 第 " + (i + 1) +
                        " 槽为空名、点号开头名称或非正权重，会截断本组；该槽及后项不补位，后续候选可能全部失效。", true);
                    yield break;
                }
            }
        }
    }
}
