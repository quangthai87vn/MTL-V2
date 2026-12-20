"""Offline checks for the example contract. Requires Python 3 and jsonschema >= 4. No API calls."""
import json
from copy import deepcopy
from pathlib import Path

from jsonschema import Draft202012Validator

ROOT = Path(__file__).resolve().parent


def read(name):
    return json.loads((ROOT / name).read_text(encoding="utf-8"))


def check_objects(schema):
    if schema.get("type") == "object":
        assert schema.get("additionalProperties") is False
        assert set(schema["required"]) == set(schema["properties"])
        for child in schema["properties"].values():
            check_objects(child)
    if schema.get("type") == "array":
        check_objects(schema["items"])


schema = read("intake.schema.json")
request = read("responses.example.json")
test_data = read("cases.vi.json")["cases"]
Draft202012Validator.check_schema(schema)
check_objects(schema)
validator = Draft202012Validator(schema)
assert request["text"]["format"]["schema"] == schema
assert request["text"]["format"]["type"] == "json_schema"
assert request["text"]["format"]["strict"] is True and request["store"] is False
assert request["instructions"] == (ROOT / "instructions.vi.txt").read_text(encoding="utf-8").strip()
assert request["input"] == test_data[0]["text"]
assert len({case["id"] for case in test_data}) == len(test_data) == 16
for case in test_data:
    expected = case["exampleExtraction"]
    validator.validate(expected)
    assert case["expectedBackend"] in ("review", "clarify", "finance_review", "private_review", "ignore")
    assert (expected["financialMention"] is True) == (case["expectedBackend"] == "finance_review")
    assert (expected["sensitive"] is True) == (case["expectedBackend"] == "private_review")
    if case["expectedBackend"] == "review":
        assert expected["customerRef"] and all(d["modelSpoken"] for d in expected["devices"])
    for device in expected["devices"]:
        assert set(device["accessories"]).isdisjoint(device["excludedAccessories"])
        if device["accessoriesState"] in ("not_mentioned", "none"):
            assert not device["accessories"] and not device["excludedAccessories"]
    for error in ("missing", "extra", "enum", "type"):
        sample = deepcopy(expected)
        if error == "missing":
            sample.pop("financialMention")
        if error == "extra":
            sample["executePayment"] = True
        if error == "enum":
            sample["intent"] = "execute"
        if error == "type":
            sample["devices"] = "fake"
        assert not validator.is_valid(sample)
print("Verified 16 example outputs and rejected 64 malformed variants locally.")
print("No API calls. Does not measure recognition or extraction accuracy.")
