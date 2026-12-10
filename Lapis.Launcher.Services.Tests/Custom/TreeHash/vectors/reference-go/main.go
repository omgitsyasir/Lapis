// Reference implementation of lapis-tree-v1 in Go, with lukechampine.com/blake3 (what LapisPacker uses).
// It never reads a real folder: it hashes the files cases.json declares, so its output (vectors.json) is an
// independent answer the .NET TreeHashService, which walks those files once written to disk, must match.
//
//	go run . ../cases.json ../vectors.json
package main

import (
	"bytes"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"sort"
	"strconv"
	"strings"

	"golang.org/x/text/unicode/norm"
	"lukechampine.com/blake3"
)

var builtIn = []string{"lapis_tree.json", ".lapis-vanilla/", ".lancommander/", ".lapispacker/", "lapis_manifest.json"}

type file struct {
	Path   string `json:"path"`
	Text   string `json:"text,omitempty"`
	Base64 string `json:"base64,omitempty"`
	Repeat string `json:"repeat,omitempty"`
	Size   int    `json:"size,omitempty"`
}

type entry struct {
	Path   string `json:"path"`
	Size   int    `json:"size"`
	Blake3 string `json:"blake3"`
}

type expected struct {
	Exclude []string `json:"exclude"`
	Entries []entry  `json:"entries"`
	Root    string   `json:"root"`
}

type tree struct {
	Name     string    `json:"name"`
	Exclude  []string  `json:"exclude"`
	Files    []file    `json:"files"`
	Expected *expected `json:"expected,omitempty"`
}

type digest struct {
	Input string `json:"input"`
	Hex   string `json:"hex"`
}

type cases struct {
	Blake3 []string `json:"blake3"`
	Trees  []tree   `json:"trees"`
}

type vectors struct {
	Spec        string   `json:"spec"`
	GeneratedBy string   `json:"generatedBy"`
	Blake3      []digest `json:"blake3"`
	Trees       []tree   `json:"trees"`
}

func sum(b []byte) string {
	h := blake3.Sum256(b)
	return hex.EncodeToString(h[:])
}

func content(f file) []byte {
	switch {
	case f.Base64 != "":
		b, err := base64.StdEncoding.DecodeString(f.Base64)
		if err != nil {
			panic(err)
		}
		return b
	case f.Repeat == "mod251":
		b := make([]byte, f.Size)
		for i := range b {
			b[i] = byte(i % 251)
		}
		return b
	default:
		return []byte(f.Text)
	}
}

func asciiLower(s string) string {
	b := []byte(s)
	for i, c := range b {
		if c >= 'A' && c <= 'Z' {
			b[i] = c + 32
		}
	}
	return string(b)
}

func normalizePattern(p string) string {
	p = strings.ReplaceAll(strings.TrimSpace(p), `\`, "/")
	for strings.Contains(p, "//") {
		p = strings.ReplaceAll(p, "//", "/")
	}
	for strings.HasPrefix(p, "./") {
		p = p[2:]
	}
	p = strings.TrimLeft(p, "/")
	if p == "" {
		return ""
	}
	return asciiLower(norm.NFC.String(p))
}

func effective(extra []string) []string {
	seen := map[string]bool{}
	var out []string
	for _, p := range append(append([]string{}, builtIn...), extra...) {
		if n := normalizePattern(p); n != "" && !seen[n] {
			seen[n] = true
			out = append(out, n)
		}
	}
	sort.Strings(out) // Go compares strings by bytes: UTF-8 order
	return out
}

func matchSegment(p, t []rune) bool {
	pi, ti, star, mark := 0, 0, -1, 0
	for ti < len(t) {
		if pi < len(p) && (p[pi] == '?' || (p[pi] != '*' && p[pi] == t[ti])) {
			pi++
			ti++
		} else if pi < len(p) && p[pi] == '*' {
			star = pi
			pi++
			mark = ti
		} else if star >= 0 {
			pi = star + 1
			mark++
			ti = mark
		} else {
			return false
		}
	}
	for pi < len(p) && p[pi] == '*' {
		pi++
	}
	return pi == len(p)
}

func matchSegments(p []string, path []string) bool {
	if len(p) == 0 {
		return len(path) == 0
	}
	if p[0] == "**" {
		if len(p) == 1 {
			return true
		}
		for skip := 0; skip <= len(path); skip++ {
			if matchSegments(p[1:], path[skip:]) {
				return true
			}
		}
		return false
	}
	if len(path) == 0 || !matchSegment([]rune(p[0]), []rune(path[0])) {
		return false
	}
	return matchSegments(p[1:], path[1:])
}

func matches(patterns []string, path string, dir bool) bool {
	segs := strings.Split(asciiLower(path), "/")
	for _, p := range patterns {
		dirOnly := strings.HasSuffix(p, "/")
		if dirOnly && !dir {
			continue
		}
		if matchSegments(strings.Split(strings.TrimSuffix(p, "/"), "/"), segs) {
			return true
		}
	}
	return false
}

func excluded(patterns []string, path string) bool {
	if matches(patterns, path, false) {
		return true
	}
	for i := 0; i < len(path); i++ {
		if path[i] == '/' && matches(patterns, path[:i], true) {
			return true
		}
	}
	return false
}

func compute(t tree) expected {
	ex := effective(t.Exclude)
	var entries []entry
	for _, f := range t.Files {
		path := norm.NFC.String(f.Path)
		if excluded(ex, path) {
			continue
		}
		b := content(f)
		entries = append(entries, entry{Path: path, Size: len(b), Blake3: sum(b)})
	}
	sort.Slice(entries, func(i, j int) bool { return entries[i].Path < entries[j].Path })

	var canonical bytes.Buffer
	canonical.WriteString("lapis-tree-v1\n")
	for _, p := range ex {
		canonical.WriteString("x\t" + p + "\n")
	}
	for _, e := range entries {
		canonical.WriteString("f\t" + strconv.Itoa(e.Size) + "\t" + e.Blake3 + "\t" + e.Path + "\n")
	}
	if entries == nil {
		entries = []entry{}
	}
	return expected{Exclude: ex, Entries: entries, Root: "tree:blake3:" + sum(canonical.Bytes())}
}

func main() {
	if len(os.Args) != 3 {
		fmt.Fprintln(os.Stderr, "usage: go run . cases.json vectors.json")
		os.Exit(2)
	}
	raw, err := os.ReadFile(os.Args[1])
	if err != nil {
		panic(err)
	}
	var c cases
	if err := json.Unmarshal(raw, &c); err != nil {
		panic(err)
	}
	out := vectors{Spec: "lapis-tree-v1", GeneratedBy: "reference-go (lukechampine.com/blake3 v1.5.3)"}
	for _, s := range c.Blake3 {
		out.Blake3 = append(out.Blake3, digest{Input: s, Hex: sum([]byte(s))})
	}
	for _, t := range c.Trees {
		e := compute(t)
		t.Expected = &e
		out.Trees = append(out.Trees, t)
	}
	var buf bytes.Buffer
	enc := json.NewEncoder(&buf)
	enc.SetIndent("", "  ")
	enc.SetEscapeHTML(false)
	if err := enc.Encode(out); err != nil {
		panic(err)
	}
	if err := os.WriteFile(os.Args[2], buf.Bytes(), 0o644); err != nil {
		panic(err)
	}
}
