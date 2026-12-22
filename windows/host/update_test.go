package main

import (
	"archive/zip"
	"bytes"
	"crypto/sha256"
	"errors"
	"fmt"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func TestSemVer(t *testing.T) {
	ordered := []string{"1.1.0", "1.2.0-alpha", "1.2.0-alpha.1", "1.2.0-alpha.beta", "1.2.0-beta",
		"1.2.0-beta.2", "1.2.0-beta.11", "1.2.0-rc.1", "v1.2.0", "1.10.0", "999999999999999999999.0.0"}
	for i, a := range ordered {
		v, ok := parseVersion(a)
		if !ok {
			t.Fatal(a)
		}
		equal, ok := parseVersion(a + "+build.01")
		if !ok || v.compare(equal) != 0 {
			t.Fatal("metadata", a)
		}
		for _, b := range ordered[i+1:] {
			w, ok := parseVersion(b)
			if !ok || v.compare(w) >= 0 || w.compare(v) <= 0 {
				t.Fatal(a, b)
			}
		}
	}
	for _, bad := range []string{"", "1", "v1.2", "01.0.0", "1.00.0", "1.0.1.0", "v1.0.0-01", "1.0.0-", "1.0.0-a..b", "1.0.0+", "1.0.0+!", "1.2.3\n"} {
		if _, ok := parseVersion(bad); ok {
			t.Fatal("accepted", bad)
		}
	}
}

const releaseJSON = `{
	"tag_name":"v1.3.0","html_url":"https://github.com/stenpten/NanoSnip/releases/tag/v1.3.0","body":"Fixes\nand features",
	"assets":[
		{"name":"NanoSnip-macos.zip","browser_download_url":"https://github.com/stenpten/NanoSnip/releases/download/v1.3.0/NanoSnip-macos.zip"},
		{"name":"NanoSnip-v1.3.0-win-x64.zip","browser_download_url":"https://github.com/stenpten/NanoSnip/releases/download/v1.3.0/NanoSnip-v1.3.0-win-x64.zip"},
		{"name":"SHA256SUMS.txt","browser_download_url":"https://github.com/stenpten/NanoSnip/releases/download/v1.3.0/SHA256SUMS.txt"}
	]
}`

func TestRelease(t *testing.T) {
	r, err := parseRelease([]byte(releaseJSON), "1.2.0")
	if err != nil || r.Tag != "v1.3.0" || r.Page != releasesURL+"tag/v1.3.0" || r.Body != "Fixes\nand features" ||
		r.zip.Name != "NanoSnip-v1.3.0-win-x64.zip" || r.sums.Name != sumsName {
		t.Fatal(r, err)
	}
	for _, bad := range []string{"{}", "[]", strings.Replace(releaseJSON, "github.com", "github.com.invalid", 1),
		strings.Replace(releaseJSON, "v1.3.0", "invalid", 1)} {
		if _, err := parseRelease([]byte(bad), "1.2.0"); err == nil {
			t.Fatal("bad release", bad)
		}
	}
	foreign := strings.ReplaceAll(releaseJSON, "github.com/stenpten/NanoSnip/releases/download", "other.invalid/download")
	r, err = parseRelease([]byte(foreign), "1.2.0")
	if err != nil || r.zip.Name != "" || r.sums.Name != "" {
		t.Fatal("untrusted download", r, err)
	}
	if _, err = prepareUpdate(r, t.TempDir()); err != errManual {
		t.Fatal(err)
	}
}

func TestCheckUpdate(t *testing.T) {
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, req *http.Request) {
		if req.Method != "GET" || req.UserAgent() != "NanoSnip/"+appVersion || req.URL.RawQuery != "" ||
			req.Header.Get("Authorization") != "" || req.Header.Get("Cookie") != "" {
			t.Error(req)
		}
		switch req.URL.Path {
		case "/repos/stenpten/NanoSnip/releases/latest":
			fmt.Fprint(w, releaseJSON)
		case "/redirect":
			http.Redirect(w, req, "/repos/stenpten/NanoSnip/releases/latest", 302)
		case "/rate":
			w.WriteHeader(403)
		default:
			t.Error(req.URL)
		}
	}))
	defer server.Close()
	endpoint := server.URL + strings.TrimPrefix(latestURL, "https://api.github.com")
	if s := updateReply(checkUpdate(endpoint, "1.2.0")); s != "UpdateAvailable 1.3.0 "+releasesURL+"tag/v1.3.0" {
		t.Fatal(s)
	}
	for _, v := range []string{"v1.3.0", "2.0.0"} {
		if s := updateReply(checkUpdate(endpoint, v)); s != "UpdateLatest "+appVersion {
			t.Fatal(s)
		}
	}
	for _, path := range []string{"/redirect", "/rate"} {
		if s := updateReply(checkUpdate(server.URL+path, "1.2.0")); !strings.HasPrefix(s, "UpdateError ") {
			t.Fatal(s)
		}
	}
	server.Close()
	if _, err := checkUpdate(endpoint, "1.2.0"); !errors.Is(err, errNetwork) {
		t.Fatal(err)
	}
}

func TestCheckUpdateRedirect(t *testing.T) {
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, req *http.Request) {
		switch req.URL.Path {
		case "/latest-ok":
			if req.Method != http.MethodHead {
				t.Errorf("expected HEAD, got %s", req.Method)
			}
			w.Header().Set("Location", releasesURL+"tag/v1.4.0")
			w.WriteHeader(http.StatusFound)
		case "/latest-bad":
			w.Header().Set("Location", "https://evil.invalid/releases/tag/v1.4.0")
			w.WriteHeader(http.StatusFound)
		case "/api-rate-limited":
			w.WriteHeader(http.StatusForbidden)
		case "/api-ok":
			fmt.Fprint(w, releaseJSON)
		default:
			w.WriteHeader(http.StatusNotFound)
		}
	}))
	defer server.Close()

	// Succeeds via redirect even when GitHub REST API returns 403 rate limit
	r, err := checkLatest(server.URL+"/api-rate-limited", server.URL+"/latest-ok", "1.3.0")
	if err != nil || r == nil || r.Tag != "v1.4.0" || r.zip.Name != "NanoSnip-v1.4.0-win-x64.zip" || r.sums.Name != sumsName {
		t.Fatal("redirect update failed:", r, err)
	}
	// Already up to date
	r, err = checkLatest(server.URL+"/api-rate-limited", server.URL+"/latest-ok", "1.4.0")
	if err != nil || r != nil {
		t.Fatal("expected latest:", r, err)
	}
	// Rejects untrusted redirect host
	if _, err = checkUpdateViaRedirect(server.URL+"/latest-bad", "1.3.0"); err != errRelease {
		t.Fatal("expected errRelease for untrusted redirect:", err)
	}
	// Falls back to API when redirect fails
	r, err = checkLatest(server.URL+"/api-ok", server.URL+"/missing", "1.2.0")
	if err != nil || r == nil || r.Tag != "v1.3.0" {
		t.Fatal("fallback to API failed:", r, err)
	}
}

func TestUpdatesOptIn(t *testing.T) {
	old := configPath
	defer func() { configPath = old }()
	configPath = filepath.Join(t.TempDir(), "settings.json")
	s, err := loadSettings()
	if err != nil || s.CheckUpdatesOnStartup {
		t.Fatal(s, err)
	}
	tr := tray{}
	s.CheckUpdatesOnStartup = true
	if err := saveSettings(s); err != nil {
		t.Fatal(err)
	}
	if tr.handleSettings("Reload") != "OK" || !tr.config.CheckUpdatesOnStartup {
		t.Fatal(tr.config)
	}
	if err := os.WriteFile(configPath, []byte("{}"), 0600); err != nil {
		t.Fatal(err)
	}
	if tr.handleSettings("Reload") != "OK" || tr.config.CheckUpdatesOnStartup {
		t.Fatal(tr.config)
	}
}

func TestSHA256SUMS(t *testing.T) {
	hash := sha256.Sum256([]byte("test"))
	line := fmt.Sprintf("%X *test.zip\r\n", hash)
	got, err := checksum("\ufeff"+line+"abc  test.zip.bak", "test.zip")
	if err != nil || got != hash {
		t.Fatal(got, err)
	}
	for _, bad := range []string{line + line, strings.Repeat("z", 64) + "  test.zip", "abcd  test.zip", line + "bad  test.zip"} {
		if _, err := checksum(bad, "test.zip"); err != errChecksum {
			t.Fatal(bad, err)
		}
	}
	if _, err := checksum(line, "other.zip"); err != errMissingSum {
		t.Fatal(err)
	}
}

func writeTestFile(t *testing.T, dir, name string, data []byte) {
	t.Helper()
	if err := os.WriteFile(filepath.Join(dir, name), data, 0600); err != nil {
		t.Fatal(err)
	}
}

func TestVerifiedDownload(t *testing.T) {
	var payload bytes.Buffer
	z := zip.NewWriter(&payload)
	for _, name := range []string{"NanoSnip.exe", "NanoSnip.Editor.exe", "../untrusted.exe"} {
		w, err := z.Create(name)
		if err != nil {
			t.Fatal(err)
		}
		if _, err = w.Write([]byte("new " + name)); err != nil {
			t.Fatal(err)
		}
	}
	if err := z.Close(); err != nil {
		t.Fatal(err)
	}
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, req *http.Request) {
		switch req.URL.Path {
		case "/zip":
			w.Write(payload.Bytes())
		case "/tampered":
			w.Write([]byte("tampered"))
		case "/sums":
			fmt.Fprintf(w, "%x  test.zip\n", sha256.Sum256(payload.Bytes()))
		case "/missing":
			fmt.Fprintf(w, "%x  other.zip\n", sha256.Sum256(payload.Bytes()))
		default:
			t.Error(req.URL)
		}
	}))
	defer server.Close()
	base := t.TempDir()
	for _, name := range binaries {
		writeTestFile(t, base, name, []byte("old"))
	}
	r := &release{zip: asset{"test.zip", server.URL + "/tampered"}, sums: asset{sumsName, server.URL + "/sums"}}
	if _, err := prepareUpdate(r, base); err != errChecksum {
		t.Fatal("tampered", err)
	}
	r.sums.URL = server.URL + "/missing"
	if _, err := prepareUpdate(r, base); err != errManual {
		t.Fatal("missing", err)
	}
	if files, err := os.ReadDir(base); err != nil || len(files) != 2 {
		t.Fatal("leaked files", files, err)
	}
	r.sums.URL = server.URL + "/sums"
	r.zip.URL = server.URL + "/zip"
	target := filepath.Join(base, binaries[0])
	if err := os.Chmod(target, 0400); err != nil {
		t.Fatal(err)
	}
	_, readOnlyErr := prepareUpdate(r, base)
	if err := os.Chmod(target, 0600); err != nil {
		t.Fatal(err)
	}
	if readOnlyErr != errManual {
		t.Fatal("read-only fallback", readOnlyErr)
	}
	dir, err := prepareUpdate(r, base)
	if err != nil {
		t.Fatal(err)
	}
	for _, name := range binaries {
		newData, err := os.ReadFile(filepath.Join(dir, name))
		if err != nil || string(newData) != "new "+name {
			t.Fatal(name, err)
		}
		old, err := os.ReadFile(filepath.Join(base, name))
		if err != nil || string(old) != "old" {
			t.Fatal(name, err)
		}
	}
	if _, err := os.Stat(filepath.Join(base, "untrusted.exe")); !os.IsNotExist(err) {
		t.Fatal("escaped archive")
	}
}

// Exercise the real script in isolated directories. A local Windows utility
// stands in for the host and exits immediately, without launching NanoSnip.
func TestInstaller(t *testing.T) {
	stub, err := os.ReadFile(filepath.Join(os.Getenv("SystemRoot"), "System32", "hostname.exe"))
	if err != nil {
		t.Fatal(err)
	}
	for _, rollback := range []bool{false, true} {
		base := t.TempDir()
		dir, err := os.MkdirTemp(base, ".nanosnip-update-")
		if err != nil {
			t.Fatal(err)
		}
		writeTestFile(t, dir, "install.ps1", installer)
		writeTestFile(t, base, "NanoSnip.exe", stub)
		writeTestFile(t, base, "NanoSnip.Editor.exe", []byte("old"))
		writeTestFile(t, dir, "NanoSnip.Editor.exe", []byte("new"))
		want := "old"
		if !rollback {
			writeTestFile(t, dir, "NanoSnip.exe", stub)
			want = "new"
		}
		out, err := installerCommand(dir, 0, 0).CombinedOutput()
		if (err != nil) != rollback || !bytes.Contains(out, []byte("Ready")) {
			t.Fatalf("%s: %v", out, err)
		}
		file, err := os.ReadFile(filepath.Join(base, "NanoSnip.Editor.exe"))
		if err != nil || string(file) != want {
			t.Fatalf("expected %s, got %s (%s)", want, file, out)
		}
		if _, err = os.Stat(dir); !os.IsNotExist(err) {
			t.Fatalf("stage not removed: %s", out)
		}
	}
}

func TestShutdownIdleEditor(t *testing.T) {
	e := editor{exe: os.Getenv("NANOSNIP_TEST_EDITOR")}
	if e.exe == "" {
		t.Skip("opt in with windows/build.ps1 -Integration")
	}
	if err := e.start(); err != nil {
		t.Fatal(err)
	}
	if reply, err := e.exchange(&frame{command: "Shutdown"}); reply != "Done" || err != nil {
		t.Fatal(reply, err)
	}
	select {
	case <-e.exited:
	case <-time.After(5 * time.Second):
		t.Fatal("idle editor still running after update shutdown")
	}
}
