package main

import (
	"bytes"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"strings"
	"time"
)

var appVersion = "1.3.0"

const (
	latestURL     = "https://api.github.com/repos/stenpten/NanoSnip/releases/latest"
	releasesURL   = "https://github.com/stenpten/NanoSnip/releases/"
	latestPageURL = releasesURL + "latest"
	sumsName      = "SHA256SUMS.txt"
)

type version struct {
	core, pre []string
}

func numeric(s string) bool {
	return s != "" && strings.Trim(s, "0123456789") == ""
}

func identifiers(s string, prerelease bool) ([]string, bool) {
	parts := strings.Split(s, ".")
	for _, p := range parts {
		if p == "" || strings.Trim(p, "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ-") != "" ||
			(prerelease && len(p) > 1 && p[0] == '0' && numeric(p)) {
			return nil, false
		}
	}
	return parts, true
}

func parseVersion(tag string) (version, bool) {
	raw, build, hasBuild := strings.Cut(strings.TrimPrefix(tag, "v"), "+")
	if hasBuild {
		if _, ok := identifiers(build, false); !ok {
			return version{}, false
		}
	}
	base, pre, hasPre := strings.Cut(raw, "-")
	v := version{core: strings.Split(base, ".")}
	if len(v.core) != 3 {
		return version{}, false
	}
	for _, p := range v.core {
		if !numeric(p) || len(p) > 1 && p[0] == '0' {
			return version{}, false
		}
	}
	if hasPre {
		var ok bool
		v.pre, ok = identifiers(pre, true)
		if !ok {
			return version{}, false
		}
	}
	return v, true
}

// Compare numeric identifiers by length first so even very large numbers are exact.
func compareID(a, b string) int {
	an, bn := numeric(a), numeric(b)
	switch {
	case an && !bn:
		return -1
	case bn && !an:
		return 1
	case an && len(a) != len(b):
		return len(a) - len(b)
	default:
		return strings.Compare(a, b)
	}
}

func (v version) compare(other version) int {
	for i, p := range v.core {
		if n := compareID(p, other.core[i]); n != 0 {
			return n
		}
	}
	if len(v.pre) == 0 || len(other.pre) == 0 {
		return len(other.pre) - len(v.pre)
	}
	for i := 0; i < min(len(v.pre), len(other.pre)); i++ {
		if n := compareID(v.pre[i], other.pre[i]); n != 0 {
			return n
		}
	}
	return len(v.pre) - len(other.pre)
}

type asset struct {
	Name string `json:"name"`
	URL  string `json:"browser_download_url"`
}

type release struct {
	Tag       string  `json:"tag_name"`
	Page      string  `json:"html_url"`
	Body      string  `json:"body"`
	Assets    []asset `json:"assets"`
	zip, sums asset
}

var errRelease = errors.New("GitHub 发布信息无效，请稍后重试。")

func parseRelease(data []byte, current string) (*release, error) {
	var r release
	if json.Unmarshal(data, &r) != nil {
		return nil, errRelease
	}
	latest, ok := parseVersion(r.Tag)
	local, valid := parseVersion(current)
	if !ok || !valid || r.Page != releasesURL+"tag/"+r.Tag {
		return nil, errRelease
	}
	if latest.compare(local) <= 0 {
		return nil, nil
	}
	number := strings.TrimPrefix(r.Tag, "v")
	for _, a := range r.Assets {
		if a.URL != releasesURL+"download/"+r.Tag+"/"+a.Name {
			continue
		}
		switch a.Name {
		case "NanoSnip-" + number + "-win-x64.zip", "NanoSnip-v" + number + "-win-x64.zip", "NanoSnip-win-x64.zip":
			if r.zip.Name != "" {
				return nil, errRelease
			}
			r.zip = a
		case sumsName:
			if r.sums.Name != "" {
				return nil, errRelease
			}
			r.sums = a
		}
	}
	r.Assets = nil
	return &r, nil
}

var errNetwork = errors.New("无法连接 GitHub，请检查网络或稍后重试。")

// Each operation owns its transport. Never forward a release check to another URL.
// Only explicit package downloads may follow GitHub's signed asset redirects.
func download(url string, assetDownload bool, dst io.Writer, limit int64) error {
	client := http.Client{
		Timeout:   5 * time.Second,
		Transport: &http.Transport{DisableKeepAlives: true},
		CheckRedirect: func(req *http.Request, via []*http.Request) error {
			host := req.URL.Host
			if !assetDownload || len(via) > 3 || req.URL.Scheme != "https" || req.URL.User != nil ||
				(host != "release-assets.githubusercontent.com" && host != "objects.githubusercontent.com" && host != "github-releases.githubusercontent.com") {
				return http.ErrUseLastResponse
			}
			req.Header.Del("Referer")
			return nil
		},
	}
	if assetDownload {
		client.Timeout = 60 * time.Second
	}
	defer client.CloseIdleConnections()
	req, err := http.NewRequest(http.MethodGet, url, nil)
	if err != nil || req.URL.User != nil {
		return errRelease
	}
	req.Header.Set("User-Agent", "NanoSnip/"+appVersion)
	resp, err := client.Do(req)
	if err != nil {
		return errNetwork
	}
	defer resp.Body.Close()
	if assetDownload && (resp.StatusCode == http.StatusNotFound || resp.StatusCode == http.StatusGone) {
		return errManual
	}
	if resp.StatusCode != http.StatusOK {
		return fmt.Errorf("GitHub 返回 HTTP %d，请稍后重试。", resp.StatusCode)
	}
	n, err := io.Copy(dst, io.LimitReader(resp.Body, limit+1))
	if err != nil {
		return errNetwork
	}
	if n > limit {
		return errRelease
	}
	return nil
}

func parseRedirectRelease(location, current string) (*release, error) {
	prefix := releasesURL + "tag/"
	if !strings.HasPrefix(location, prefix) {
		return nil, errRelease
	}
	tag := strings.TrimPrefix(location, prefix)
	if tag == "" || strings.ContainsAny(tag, "/?#") {
		return nil, errRelease
	}
	latest, ok := parseVersion(tag)
	local, valid := parseVersion(current)
	if !ok || !valid {
		return nil, errRelease
	}
	if latest.compare(local) <= 0 {
		return nil, nil
	}
	number := strings.TrimPrefix(tag, "v")
	zipName := "NanoSnip-v" + number + "-win-x64.zip"
	return &release{
		Tag:  tag,
		Page: prefix + tag,
		zip:  asset{Name: zipName, URL: releasesURL + "download/" + tag + "/" + zipName},
		sums: asset{Name: sumsName, URL: releasesURL + "download/" + tag + "/" + sumsName},
	}, nil
}

// Check the public releases/latest redirect via HEAD to avoid GitHub REST API's
// 60 req/hr per-IP anonymous rate limit (common behind shared proxies/VPNs).
func checkUpdateViaRedirect(pageURL, current string) (*release, error) {
	client := http.Client{
		Timeout:   5 * time.Second,
		Transport: &http.Transport{DisableKeepAlives: true},
		CheckRedirect: func(req *http.Request, via []*http.Request) error {
			return http.ErrUseLastResponse
		},
	}
	defer client.CloseIdleConnections()
	req, err := http.NewRequest(http.MethodHead, pageURL, nil)
	if err != nil || req.URL.User != nil {
		return nil, errRelease
	}
	req.Header.Set("User-Agent", "NanoSnip/"+appVersion)
	resp, err := client.Do(req)
	if err != nil {
		return nil, errNetwork
	}
	defer resp.Body.Close()
	if resp.StatusCode == http.StatusMovedPermanently || resp.StatusCode == http.StatusFound ||
		resp.StatusCode == http.StatusSeeOther || resp.StatusCode == http.StatusTemporaryRedirect ||
		resp.StatusCode == http.StatusPermanentRedirect {
		return parseRedirectRelease(resp.Header.Get("Location"), current)
	}
	return nil, fmt.Errorf("GitHub 返回 HTTP %d，请稍后重试。", resp.StatusCode)
}

func checkUpdate(url, current string) (*release, error) {
	var body bytes.Buffer
	if err := download(url, false, &body, 1<<20); err != nil {
		return nil, err
	}
	return parseRelease(body.Bytes(), current)
}

func checkLatest(apiURL, pageURL, current string) (*release, error) {
	r, err := checkUpdateViaRedirect(pageURL, current)
	if err == nil {
		return r, nil
	}
	r2, err2 := checkUpdate(apiURL, current)
	if err2 == nil {
		return r2, nil
	}
	return nil, err
}

func updateReply(r *release, err error) string {
	if err != nil {
		return "UpdateError " + err.Error()
	}
	if r == nil {
		return "UpdateLatest " + appVersion
	}
	return "UpdateAvailable " + strings.TrimPrefix(r.Tag, "v") + " " + r.Page
}

type updateResult struct {
	release *release
	err     error
}

// All state changes happen on the window thread. A manual request can join
// the single startup check without a second connection or a polling worker.
func (t *tray) beginCheck(notify bool, reply chan string) {
	if reply != nil {
		t.checkReply = reply
	}
	t.notifyCheck = t.notifyCheck || notify
	if t.checking {
		return
	}
	t.checking = true
	go func() {
		r, err := checkLatest(latestURL, latestPageURL, appVersion)
		t.checked <- updateResult{r, err}
		post.Call(t.window, checkMessage, 0, 0)
	}()
}

func (t *tray) finishCheck(res updateResult) {
	r, err := res.release, res.err
	t.checking = false
	if t.checkReply != nil {
		t.checkReply <- updateReply(r, err)
		t.checkReply = nil
	}
	if err == nil {
		if r != nil && (t.available == nil || t.available.Tag != r.Tag) {
			t.balloon("发现新版本 v"+strings.TrimPrefix(r.Tag, "v")+"，右键托盘图标可更新。", false)
		} else if r == nil && t.notifyCheck {
			t.balloon("已是最新版 v"+appVersion, false)
		}
		if r != nil {
			r.Body = ""
		} // The tray only needs the tag and URLs after notification.
		t.available = r
	} else if t.notifyCheck {
		t.balloon(err.Error(), true)
	}
	t.notifyCheck = false
}

var (
	errMissingSum = errors.New("没有对应的 SHA-256 校验记录")
	errChecksum   = errors.New("SHA-256 校验失败，更新已中止。")
)

// Accept the text and binary markers emitted by shasum/sha256sum.
// A single exact filename must resolve to exactly 32 bytes.
func checksum(sums, name string) ([sha256.Size]byte, error) {
	var digest [sha256.Size]byte
	found := false
	for _, line := range strings.Split(strings.TrimPrefix(sums, "\uFEFF"), "\n") {
		fields := strings.Fields(line)
		if len(fields) < 2 || strings.TrimPrefix(fields[1], "*") != name {
			continue
		}
		if found || len(fields) != 2 || len(fields[0]) != sha256.Size*2 {
			return digest, errChecksum
		}
		if _, err := hex.Decode(digest[:], []byte(fields[0])); err != nil {
			return digest, errChecksum
		}
		found = true
	}
	if !found {
		return digest, errMissingSum
	}
	return digest, nil
}
