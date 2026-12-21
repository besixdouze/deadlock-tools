"""Tests for game_tracking.py's pure parts, on small synthetic files. Run: python -m unittest discover -s tools/watch"""

import unittest

import game_tracking as gt

OLD_VDATA = """<!-- kv3 encoding:text -->
{
\tgeneric_data_type = "CitadelHeroData_t"
\thero_base =
\t{
\t\tm_HeroID = 0
\t}
\thero_alpha =
\t{
\t\tm_HeroID = 1
\t\tm_strModelName = resource_name:"models/heroes/alpha/alpha.vmdl"
\t\tm_bInDevelopment = false
\t\tm_mapStats =
\t\t{
\t\t\tm_flSpeed = 1.0
\t\t}
\t}
\thero_beta =
\t{
\t\tm_HeroID = 2
\t}
\tother_record =
\t{
\t\tm_x = 1
\t}
}
"""

NEW_VDATA = OLD_VDATA.replace(
    'models/heroes/alpha/alpha.vmdl"', 'models/heroes_wip/alpha/alpha_v2.vmdl"').replace(
    "\t\t\tm_flSpeed = 1.0", "\t\t\tm_flSpeed = 2.0").replace(
    "hero_beta", "hero_gamma").replace("m_HeroID = 2", "m_HeroID = 3")


class GameTrackingTests(unittest.TestCase):
    def test_reads_the_build_from_steam_inf(self):
        self.assertEqual(gt.client_version("ClientVersion=6916\nServerVersion=6916\n"), 6916)
        with self.assertRaises(ValueError):
            gt.client_version("ServerVersion=6916\n")

    def test_finds_only_hero_records(self):
        self.assertEqual(sorted(gt.hero_records(OLD_VDATA)), ["hero_alpha", "hero_base", "hero_beta"])

    def test_reads_a_records_own_keys_not_nested_ones(self):
        fields = gt.record_fields(gt.hero_records(OLD_VDATA)["hero_alpha"])
        self.assertEqual(fields["m_strModelName"], 'resource_name:"models/heroes/alpha/alpha.vmdl"')
        self.assertNotIn("m_flSpeed", fields)

    def test_lists_added_removed_and_changed_heroes(self):
        changes = gt.compare_heroes(OLD_VDATA, NEW_VDATA)
        self.assertEqual(changes.added, ["hero_gamma"])
        self.assertEqual(changes.removed, ["hero_beta"])
        keys, other = changes.changed["hero_alpha"]
        self.assertEqual(keys, ['m_strModelName: resource_name:"models/heroes/alpha/alpha.vmdl" -> '
                                'resource_name:"models/heroes_wip/alpha/alpha_v2.vmdl"'])
        self.assertEqual(other, 2)  # the nested speed line, old and new

    def test_compares_the_file_list_by_crc(self):
        old = gt.file_entries("models/heroes/a/a.vmdl_c CRC:0011 size:5\n"
                              "models/heroes/b/b.vmdl_c CRC:0022 size:5\n"
                              "models/props/p.vmdl_c CRC:0033 size:5\n"
                              "animation/skeletons/a.vnmskel_c CRC:0044 size:5\n")
        new = gt.file_entries("models/heroes/a/a.vmdl_c CRC:0099 size:5\n"
                              "models/heroes_wip/c/c.vmdl_c CRC:0055 size:5\n"
                              "models/props/p.vmdl_c CRC:0066 size:5\n"
                              "animation/skeletons/a.vnmskel_c CRC:0044 size:5\n")
        models = gt.compare_files(old, new, gt.is_hero_model)
        self.assertEqual(models.added, ["models/heroes_wip/c/c.vmdl_c"])
        self.assertEqual(models.removed, ["models/heroes/b/b.vmdl_c"])
        self.assertEqual(models.changed, ["models/heroes/a/a.vmdl_c"])
        self.assertTrue(gt.compare_files(old, new, gt.is_skeleton).empty())

    def test_the_report_names_the_builds_and_caps_long_lists(self):
        many = gt.FileChanges(added=[f"models/heroes/x{i}.vmdl_c" for i in range(gt.LIST_LIMIT + 5)])
        body = gt.report(6916, 6917, 6916, "https://example.invalid/compare",
                         gt.HeroChanges(), many, gt.FileChanges(), gt.FileChanges(changed=["a.vnmclip_c"]))
        self.assertIn("Deadlock build 6917 is out", body)
        self.assertIn("last tested against 6916", body)
        self.assertIn("- and 5 more", body)
        self.assertIn("0 added, 0 removed, 1 changed.", body)
        self.assertIn("No hero records changed.", body)


if __name__ == "__main__":
    unittest.main()
