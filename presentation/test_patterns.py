"""The design-pattern slides (DEMO-06) only name what the code really has.

Three slides follow the architecture slide; each card gives an English name, a Turkish one, where it lives and why. Every path on
a card must exist in the repository, so moving or deleting a file breaks this test before the slide starts telling a story the code
no longer tells. The slides send nothing to the simulator (K6-A), so they need no live trial.
"""

import unittest
from html.parser import HTMLParser
from pathlib import Path

ROOT = Path(__file__).parent
REPO = ROOT.parent
TITLES = ["Mimari desenler", "Backend desenleri", "AI, iPhone ve test"]
CARDS = [7, 8, 8]


class _Slides(HTMLParser):
    """Collects every slide's title, classes and attributes, and on pattern slides the cards' parts."""

    def __init__(self):
        super().__init__()
        self.slides: list[dict] = []
        self._card: dict | None = None
        self._field: str | None = None

    def handle_starttag(self, tag, attrs):
        attr = dict(attrs)
        classes = (attr.get("class") or "").split()
        if tag == "section" and "slide" in classes:
            self.slides.append({"title": attr.get("data-title"), "classes": classes, "attrs": attr,
                                "cards": [], "asks": 0, "notes": False, "unused": False})
            self._card = None
            return
        if not self.slides:
            return
        slide = self.slides[-1]
        if tag == "article" and "pat" in classes:
            self._card = {"en": "", "tr": "", "paths": [], "why": ""}
            slide["cards"].append(self._card)
        elif tag == "button" and ("ask" in classes or "chip" in classes) or "data-q" in attr:
            slide["asks"] += 1
        elif tag == "aside" and "notes" in classes:
            slide["notes"] = True
        elif "unused" in classes:
            slide["unused"] = True
        elif self._card is not None:
            if tag == "b":
                self._field = "en"
            elif tag == "span" and "tr" in classes:
                self._field = "tr"
            elif tag == "code" and "at" in classes:
                self._card["paths"].append("")
                self._field = "paths"
            elif tag == "p":
                self._field = "why"

    def handle_endtag(self, tag):
        if tag == "article":
            self._card = None
        if tag in ("b", "span", "code", "p"):
            self._field = None

    def handle_data(self, data):
        if self._card is None or self._field is None:
            return
        if self._field == "paths":
            self._card["paths"][-1] += data.strip()
        else:
            self._card[self._field] += data


def _slides() -> list[dict]:
    parser = _Slides()
    parser.feed((ROOT / "index.html").read_text(encoding="utf-8"))
    return parser.slides


SLIDES = _slides()
TITLED = [s["title"] for s in SLIDES]
PATTERNS = [s for s in SLIDES if "patterns" in s["classes"]]


class PatternSlideTests(unittest.TestCase):
    def test_three_pattern_slides_follow_the_architecture_slide(self):
        at = TITLED.index("Mimari")
        self.assertEqual(TITLED[at + 1:at + 4], TITLES)
        self.assertEqual([s["title"] for s in PATTERNS], TITLES)

    def test_each_slide_has_its_number_of_cards(self):
        self.assertEqual([len(s["cards"]) for s in PATTERNS], CARDS)

    def test_every_card_has_two_names_a_place_and_a_reason(self):
        for slide in PATTERNS:
            for card in slide["cards"]:
                with self.subTest(slide=slide["title"], card=card["en"]):
                    self.assertTrue(card["en"].strip())
                    self.assertTrue(card["tr"].strip())
                    self.assertTrue(card["paths"])
                    self.assertTrue(card["why"].strip())

    def test_every_path_on_a_card_exists_in_the_repository(self):
        for slide in PATTERNS:
            for card in slide["cards"]:
                for path in card["paths"]:
                    with self.subTest(card=card["en"], path=path):
                        self.assertTrue((REPO / path).exists(), f"{path} is not in the repository")

    def test_pattern_slides_send_nothing_to_the_phone(self):
        for slide in PATTERNS:
            with self.subTest(slide=slide["title"]):
                self.assertEqual(slide["asks"], 0)
                self.assertNotIn("data-phone", slide["attrs"])

    def test_every_pattern_slide_has_speaker_notes(self):
        for slide in PATTERNS:
            with self.subTest(slide=slide["title"]):
                self.assertTrue(slide["notes"])

    def test_the_first_slide_says_what_was_left_out_on_purpose(self):
        self.assertTrue(PATTERNS[0]["unused"])


if __name__ == "__main__":
    unittest.main()
