using For_the_Darkest_Dungeon.DefinitionDarkest;

namespace For_the_Darkest_Dungeon.Error
{
	/// <summary>净字符串容量不含终止符；列表容量按目标游戏版本选择。</summary>
	internal static class InfoCapacityRules
	{
		internal static bool TryGet(string header, string keyword, out int count, out int length)
		{
			bool legacy = DarkestGameCompatibility.UseLegacyWin32;
			count = 0;
			length = 63;
			if (DarkestInfoData.MultiStringLengthRules.TryGetValue((header, keyword), out var rule))
			{
				count = rule.MaxArgs;
				length = rule.MaxLength == 31 ? 31 : rule.MaxLength - 1;
			}
			if (DarkestStaticSyntax.IsSkillHeader(header))
			{
				if (keyword == ".effect") count = legacy ? 8 : 16;
				else if (keyword == ".valid_modes" || keyword == ".damage_heal_base_class_ids") count = legacy ? 4 : 8;
				else if (keyword.EndsWith("_effects", System.StringComparison.Ordinal) &&
					DarkestInfoData.InfoContextMap.TryGetValue(header, out var allowed) && !allowed.Contains(keyword))
					count = legacy ? 6 : 12;
			}
			// 这十二个入口始终使用短名称槽，不能由其他 Effect 数组容量外推。
			if ((header == "spawn:" && (keyword == ".effects" || keyword == ".wave_effects")) ||
				(header == "skill_reaction:" && (keyword == ".was_hit_performer_effects" || keyword == ".was_hit_target_effects" ||
				keyword == ".was_killed_other_monsters_effects" || keyword == ".was_killed_by_hero_effects" ||
				keyword == ".was_killed_all_heroes_effects" || keyword == ".was_killed_effects")) ||
				(header == "captor_empty:" && keyword == ".capture_effects") ||
				(header == "captor_full:" && keyword == ".release_effects") ||
				(header == "death_class:" && keyword == ".change_class_effects") ||
				(header == "controller:" && keyword == ".uncontrol_effects"))
			{
				count = 4;
				length = 31;
			}
			if ((header == "hp_reaction:" || header == "death_reaction:") && keyword == ".effects") count = legacy ? 4 : 16;
			if (header == "crit:" && keyword == ".effects") count = legacy ? 4 : 8;
			if (header == "mode:" && keyword == ".always_guard_actor_base_class_ids") count = legacy ? 4 : 8;
			if (header == "mode:" && keyword == ".battle_start_effect_ids") count = 8;
			if ((header == "deaths_door:" && (keyword == ".buffs" || keyword == ".recovery_buffs" ||
				keyword == ".recovery_heart_attack_buffs" || keyword == ".enter_effects")) ||
				(header == "last_hero:" && keyword == ".buffs")) count = legacy ? 8 : 16;
			if (header == "death_class:" && keyword == ".random_monster_class_ids") count = legacy ? 4 : 8;
			if (header == "activity_modifier:" && keyword == ".override_valid_activity_ids") count = legacy ? 8 : 16;
			if (header == "quirk_modifier:" && keyword == ".incompatible_class_ids") count = legacy ? 16 : 32;
			if (!legacy && header == "inventory_item:" && keyword == ".sequential_use_effects") count = 16;
			return count > 0;
		}
	}
}
