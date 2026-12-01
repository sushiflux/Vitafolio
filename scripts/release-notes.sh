#!/bin/sh
# The text of a GitHub release: the entry of the tag's version from the customer changelog of its channel, first the English block, then the
# German one, followed by the next entries of that channel file. The release workflow and the tests use this one script.
#
#   sh scripts/release-notes.sh <tag> [changelog-file]
#
# Every channel has its own file (CHANGELOG.nightly.md, CHANGELOG.beta.md, CHANGELOG.md for a release); without a file argument the script
# takes the file of the tag's channel from the current folder (scripts/release-meta.sh reports the same name as "changelog").
#
# The changelog has one block per language (<a name="english"> first, then <a name="deutsch">), each with one "## v..." entry per version.
# All headings the commit hook has written so far are found:
#   ## v2026.11.7 (0.11 α)            ## v2026.11.1 (19.31258 β)        (older form: version, counters and symbol in the parentheses)
#   ## v2026.11.12 (13.557)           (older release form)
#   ## v2026.11.12.13.557             ## v2026.11.12.13.557 (β)        ## v2026.11.12.13.557 (α)
#   ## v2026.11.12.13.557 (β) · 2026-11-27 · Unraid                    (current form: the date, then an optional platform)
# each with an optional " · date" and " · Platform" suffix. A tag selects the channel (release / -beta / -nightly) and, for beta and nightly,
# the counters; the entry's channel and counters must agree.
#   - The entry of the tag comes first. When older entries of the same channel follow it in the file, the release text carries them too (the
#     update window of the app shows what is new from the new version's release notes, and "Alle Änderungen anzeigen" shows these entries): up
#     to 10 of them, newest first, as long as the part of the language stays below a size limit (GitHub accepts 125,000 characters per release).
#     Then every entry, the own one included, stands behind its own "## v..." heading. Without older entries the text is the bare entry.
#   - No entry for the tag (in neither language): the build has nothing a customer would notice, so the release text is the neutral
#     "No user-visible changes." / "Keine sichtbaren Änderungen." and the exit code is 0.
#   - An entry that holds only maintenance lines is printed as it is.
#   - An entry in one language only (or an empty one next to a filled one), a missing file and a file without both language blocks stop
#     with a clear message and exit code 1: that is a half-written changelog, not a build without news.

set -eu

tag="${1:-}"

if [ -z "$tag" ]; then
    echo "usage: release-notes.sh <tag> [changelog-file]" >&2
    exit 2
fi

# The file of the tag's channel (the same mapping as the "changelog" key of release-meta.sh)
case "$tag" in
    *-nightly | *-alpha) default_file=CHANGELOG.nightly.md ;;
    *-beta | *-rc*) default_file=CHANGELOG.beta.md ;;
    *) default_file=CHANGELOG.md ;;
esac
file="${2:-$default_file}"
if [ ! -f "$file" ]; then
    echo "error: $file not found." >&2
    exit 1
fi

# Bytes, not characters: the symbols are compared as their UTF-8 bytes, whatever the locale of the runner is
LC_ALL=C awk -v tag="$tag" -v file="$file" '
function fail(message) {
    print "error: " message > "/dev/stderr"
    failed = 1
    exit 1
}

# Reads a "## v..." heading: version, channel and counters go to hcore, hchan and hcnt. 0 when it is not a version heading (a "## vNEXT"
# placeholder is none). Same rules as ChangelogParser in the server.
function parse(heading,    rest, p, tok, tail, k, parts, paren, q, c) {
    rest = substr(heading, 5)
    p = index(rest, " ")
    if (p == 0) { tok = rest; tail = "" } else { tok = substr(rest, 1, p - 1); tail = substr(rest, p) }
    if (tok !~ /^[0-9][0-9][0-9][0-9]\.[0-9]+\.[0-9]+(\.[0-9]+\.[0-9]+)?$/) return 0
    k = split(tok, parts, ".")
    hcore = parts[1] "." parts[2] "." parts[3]
    hcnt = (k == 5) ? parts[4] "." parts[5] : ""
    paren = ""
    sub(/^[ \t]+/, "", tail)
    if (substr(tail, 1, 1) == "(") {
        q = index(tail, ")")
        if (q == 0) return 0
        paren = substr(tail, 2, q - 2)
        tail = substr(tail, q + 1)
    }
    sub(/^[ \t]+/, "", tail)
    sub(/[ \t]+$/, "", tail)
    if (tail != "" && index(tail, mid) != 1) return 0

    hchan = "release"
    if (index(paren, beta) > 0) hchan = "beta"
    else if (index(paren, alpha) > 0) hchan = "nightly"
    else if (index(paren, "</>") > 0 || index(paren, "-dev") > 0) hchan = "dev"
    if (hcnt == "" && match(paren, /^[ \t]*[0-9]+\.[0-9]+/)) {
        c = substr(paren, RSTART, RLENGTH)
        gsub(/[ \t]/, "", c)
        hcnt = c
    }
    return 1
}

# Does this "## v..." heading belong to the tag? Version, channel and (when both sides have them) counters.
function matches(heading) {
    if (!parse(heading)) return 0
    if (hcore != tcore || hchan != tchan) return 0
    if (hcnt != "" && tcount != "" && hcnt != tcount) return 0
    return 1
}

# The release text of a build without a customer-visible change (the umlaut of the German line as its UTF-8 bytes, like the symbols below)
function neutral() {
    printf "## English\n\nNo user-visible changes.\n\n## Deutsch\n\nKeine sichtbaren \303\204nderungen.\n"
}

function trimmed(text) {
    sub(/^\n+/, "", text)
    sub(/\n+$/, "", text)
    return text
}

# Ends the entry that is being read in the current language: an older entry is kept when it still fits the limit, and when it does not,
# no later one follows it (the entries stay a run of the newest ones)
function endcapture(    entry) {
    if (capturing == 2) {
        entry = trimmed(cur)
        if (length(more[lang]) + length(entry) + 2 <= budget) {
            more[lang] = more[lang] entry "\n\n"
            extras[lang]++
        } else full[lang] = 1
        cur = ""
    }
    capturing = 0
}

# The text of one language: the entry of the tag alone, or with its heading and the older entries behind their headings
function render(l) {
    if (extras[l] == 0) return trimmed(body[l])
    return head[l] "\n\n" trimmed(body[l]) "\n\n" trimmed(more[l])
}

BEGIN {
    beta = "\316\262"      # U+03B2
    alpha = "\316\261"     # U+03B1
    mid = "\302\267"       # U+00B7 (the dot before a date or a platform)
    maxextra = 10          # older entries per language
    budget = 40000         # bytes of older entries per language; both languages stay far below the 125,000 characters of a release body

    t = tag
    sub(/^v/, "", t)
    tchan = "release"
    if (t ~ /-beta$/) { tchan = "beta"; sub(/-beta$/, "", t) }
    else if (t ~ /-(nightly|alpha)$/) { tchan = "nightly"; sub(/-(nightly|alpha)$/, "", t) }
    else if (t ~ /-rc[0-9]+$/) { tchan = "beta"; sub(/-rc[0-9]+$/, "", t) }
    n = split(t, tp, ".")
    if (n != 3 && n != 5) fail("tag " tag " is not a version tag (v2026.11.12, v2026.11.12.13.557-beta, v2026.11.12.13.557-nightly).")
    tcore = tp[1] "." tp[2] "." tp[3]
    tcount = (n == 5) ? tp[4] "." tp[5] : ""

    lang = ""
    capturing = 0
}

{
    line = $0
    sub(/\r$/, "", line)

    if (line ~ /^<a[ \t]+(name|id)="[A-Za-z]+"/) {
        endcapture()
        name = line
        sub(/^<a[ \t]+(name|id)="/, "", name)
        sub(/".*$/, "", name)
        lang = tolower(name)
        if (lang == "english" || lang == "deutsch") seen[lang] = 1
        next
    }
    if (lang != "english" && lang != "deutsch") next

    if (capturing) {
        if (line ~ /^##[ \t]/ || line ~ /^---[ \t]*$/) endcapture()
        else {
            if (capturing == 1) body[lang] = body[lang] line "\n"
            else cur = cur line "\n"
            next
        }
    }
    if (!capturing && line ~ /^## v/) {
        if (!(lang in found) && matches(line)) {
            found[lang] = 1
            head[lang] = line
            capturing = 1
        } else if ((lang in found) && !full[lang] && extras[lang] < maxextra && !matches(line) && parse(line) && hchan == tchan) {
            cur = line "\n"
            capturing = 2
        }
    }
}

END {
    if (failed) exit 1
    endcapture()
    if (!("english" in seen) || !("deutsch" in seen)) fail(file ": the changelog needs one block per language (<a name=\"english\"> and <a name=\"deutsch\">).")
    en = trimmed(body["english"])
    de = trimmed(body["deutsch"])
    # No entry at all: a build without news for customers gets the neutral text
    if (!("english" in found) && !("deutsch" in found)) { neutral(); exit 0 }
    if (!("english" in found)) fail(file ": no English entry for " tag " (heading ## v... of that version and channel inside the English block).")
    if (!("deutsch" in found)) fail(file ": no German entry for " tag " (heading ## v... of that version and channel inside the German block).")
    if (en == "" && de == "") { neutral(); exit 0 }
    if (en == "") fail(file ": the English entry for " tag " is empty.")
    if (de == "") fail(file ": the German entry for " tag " is empty.")
    printf "## English\n\n%s\n\n## Deutsch\n\n%s\n", render("english"), render("deutsch")
}
' "$file"
