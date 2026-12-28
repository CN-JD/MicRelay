"""Score aligned UTF-8 sentences. Keep an empty line or [漏识别] for each missed utterance."""
import argparse
import json
import unicodedata
from pathlib import Path


def normalize(text):
    text = "".join(unicodedata.normalize("NFKC", text).lower().split())
    result = []
    for i, char in enumerate(text):
        if char in ".,:;!?。、“”‘’「」『』《》()[]\"'":
            # Keep numeric separators so that e.g. 1.25 does not equal 125.
            if not (char in ".,:" and 0 < i < len(text) - 1
                    and text[i - 1].isdigit() and text[i + 1].isdigit()):
                continue
        result.append(char)
    return "".join(result)


def edits(ref, got):
    """Recover one minimum-cost edit sequence, using 1-based normalized positions."""
    cost = [list(range(len(got) + 1))]
    for i, expected in enumerate(ref, 1):
        row = [i]
        for j, actual in enumerate(got, 1):
            row.append(min(cost[-1][j] + 1, row[-1] + 1,
                           cost[-1][j - 1] + (expected != actual)))
        cost.append(row)
    i, j = len(ref), len(got)
    changes = []
    while i or j:
        if i and j and ref[i - 1] == got[j - 1]:
            i, j = i - 1, j - 1
            continue
        if i and j and cost[i][j] == cost[i - 1][j - 1] + 1:
            i, j = i - 1, j - 1
            op, expected, actual = "substitute", ref[i], got[j]
        elif i and cost[i][j] == cost[i - 1][j] + 1:
            i -= 1
            op, expected, actual = "delete", ref[i], ""
        else:
            j -= 1
            op, expected, actual = "insert", "", got[j]
        changes.append(dict(op=op, position=i + 1, expected=expected, actual=actual))
    return changes[::-1]


def score(label, reference, transcript):
    if not reference or len(reference) != len(transcript):
        raise ValueError("Expected matching nonempty files, got %d reference and %d transcript "
                         "lines. Keep a blank line or [漏识别] for each missed sentence."
                         % (len(reference), len(transcript)))
    rows = []
    counts = dict(substitute=0, delete=0, insert=0)
    for line, (original, raw) in enumerate(zip(reference, transcript), 1):
        ref = normalize(original)
        if not ref:
            raise ValueError("Empty normalized reference at line %d" % line)
        got = "" if raw.strip() == "[漏识别]" else normalize(raw)
        changes = edits(ref, got)
        for change in changes:
            counts[change["op"]] += 1
        rows.append(dict(line=line, reference=original, transcript=raw,
                         normalized_reference=ref, normalized_transcript=got,
                         missed=not got, first_char_mismatch=bool(got and ref[0] != got[0]),
                         cer=len(changes) / len(ref), errors=changes))
    chars = sum(len(row["normalized_reference"]) for row in rows)
    errors = sum(counts.values())
    return dict(label=label, sentences=len(rows), reference_chars=chars, errors=errors,
                operations=counts, cer=errors / chars, cer_percent=100 * errors / chars,
                exact_sentences=sum(not row["errors"] for row in rows),
                missed_sentences=sum(row["missed"] for row in rows),
                first_char_mismatches=sum(row["first_char_mismatch"] for row in rows),
                details=rows)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--label", required=True)
    parser.add_argument("--reference", type=Path, required=True)
    parser.add_argument("--transcript", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args(argv)
    try:
        if args.out.exists() and (args.out.samefile(args.reference) or args.out.samefile(args.transcript)):
            raise ValueError("Output must differ from the input files")
        reference = args.reference.read_text(encoding="utf-8-sig").splitlines()
        transcript = args.transcript.read_text(encoding="utf-8-sig").splitlines()
        result = score(args.label, reference, transcript)
        args.out.parent.mkdir(parents=True, exist_ok=True)
        args.out.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    except (OSError, ValueError) as exc:
        parser.error(str(exc))
    print("CER {cer_percent:.2f}%  exact {exact_sentences}/{sentences}  "
          "missed {missed_sentences}".format(**result))


if __name__ == "__main__":
    main()
