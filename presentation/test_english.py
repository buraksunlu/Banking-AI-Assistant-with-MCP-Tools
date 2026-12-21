"""The English slides (DEMO-07) send exactly what the Turkish slides send.

index-en.html shows its questions in English, but the assistant only understands Turkish, so every button still sends the Turkish
question. If both pages send the same questions in the same order, the live trial of the Turkish page (live_trial.json) holds for
the English page too, and a question changed on one page but not on the other fails here.
"""

import re
import unittest
from pathlib import Path

from live_trial import abilities, cases

ROOT = Path(__file__).parent
TURKISH = (ROOT / "index.html").read_text(encoding="utf-8")
ENGLISH = (ROOT / "index-en.html").read_text(encoding="utf-8")


def attributes(html: str, name: str) -> list[str]:
    return re.findall(rf'{name}="([^"]+)"', html)


class EnglishPageTests(unittest.TestCase):
    def test_it_sends_the_same_questions_in_the_same_order(self):
        self.assertEqual(cases(ENGLISH), cases(TURKISH))
        self.assertEqual(attributes(ENGLISH, "data-q"), attributes(TURKISH, "data-q"))

    def test_the_buttons_name_the_same_tools_tabs_and_screens(self):
        for name in ("data-tool", "data-tab", "data-phone", "data-control"):
            with self.subTest(attribute=name):
                self.assertEqual(attributes(ENGLISH, name), attributes(TURKISH, name))

    def test_the_abilities_keep_their_families_tabs_and_order(self):
        turkish, english = abilities(TURKISH), abilities(ENGLISH)
        self.assertEqual(len(english["families"]), len(turkish["families"]))
        self.assertEqual([(item["f"], item.get("tab")) for item in english["items"]],
                         [(item["f"], item.get("tab")) for item in turkish["items"]])

    def test_an_english_step_is_shown_for_every_step_it_replaces(self):
        for item in abilities(ENGLISH)["items"]:
            if "say" in item:
                with self.subTest(ability=item["title"]):
                    self.assertEqual(len(item["say"]), len(item["steps"]))

    def test_it_has_as_many_slides_and_is_marked_english(self):
        self.assertEqual(ENGLISH.count('<section class="slide'), TURKISH.count('<section class="slide'))
        self.assertIn('<html lang="en">', ENGLISH)


if __name__ == "__main__":
    unittest.main()
