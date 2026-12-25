package main

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	mr "math/rand"
	"net"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"os"
	"path/filepath"
	"strings"
	"sync/atomic"
	"testing"
	"time"
)

func cfg() Config {
	return Config{Workers: 8, Probes: 8, Port: 443, MaxLatency: 60, MaxLoss: 0, Timeout: 1000, DownloadN: 10, Seconds: 1, Budget: 2048, Mode: "full", URL: "https://example.com/file"}
}
func TestProvableRejection(t *testing.T) {
	cases := []struct {
		name   string
		delays []int
		loss   float64
		sent   int
		pass   bool
	}{
		{"first failed zero loss", []int{-1, 20, 20, 20, 20, 20, 20, 20}, 0, 1, false},
		{"high mean impossible", []int{200, 200, 200, 0, 0, 0, 0, 0}, 0, 3, false},
		{"one spike can recover", []int{200, 0, 0, 0, 0, 0, 0, 0}, 0, 8, true},
		{"boundary included", []int{60, 60, 60, 60, 60, 60, 60, 60}, 0, 8, true},
		{"nonzero allowed loss", []int{-1, 20, 20, 20, 20, 20, 20, 20}, 0.125, 8, true},
		{"too many failures", []int{-1, -1, 20, 20, 20, 20, 20, 20}, 0.125, 2, false},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			c := cfg()
			c.MaxLoss = tc.loss
			i := 0
			dial := func(context.Context, string, int, time.Duration) (time.Duration, error) {
				v := tc.delays[i]
				i++
				if v < 0 {
					return 0, errors.New("timeout")
				}
				return time.Duration(v) * time.Millisecond, nil
			}
			m, n := probe(context.Background(), "1.1.1.1", c, dial)
			if n != tc.sent || (m.State == "tcp_pass") != tc.pass {
				t.Fatalf("got probes=%d state=%s", n, m.State)
			}
		})
	}
}
func TestEarlyRejectionMatchesExhaustive(t *testing.T) {
	r := mr.New(mr.NewSource(42))
	for run := 0; run < 2000; run++ {
		c := cfg()
		c.MaxLoss = []float64{0, 0.125, 0.25, 0.5, 1}[run%5]
		delays := make([]int, 8)
		sum, recv := 0, 0
		for i := range delays {
			if r.Intn(4) == 0 {
				delays[i] = -1
			} else {
				delays[i] = r.Intn(190)
				sum += delays[i]
				recv++
			}
		}
		expected := recv > 0 && float64(8-recv)/8 <= c.MaxLoss && float64(sum)/float64(recv) <= 60
		i := 0
		m, _ := probe(context.Background(), "1.1.1.1", c, func(context.Context, string, int, time.Duration) (time.Duration, error) {
			v := delays[i]
			i++
			if v < 0 {
				return 0, errors.New("timeout")
			}
			return time.Duration(v) * time.Millisecond, nil
		})
		if (m.State == "tcp_pass") != expected {
			t.Fatalf("changed qualification: %v loss=%v", delays, c.MaxLoss)
		}
	}
}
func TestSourcesAndExploration(t *testing.T) {
	dir := t.TempDir()
	file := filepath.Join(dir, "ips.txt")
	os.WriteFile(file, []byte("104.16.0.0/22\n104.16.0.0/24\n104.17.1.224/28\n2606:4700::/32\n"), 0600)
	blocks, e := readBlocks(file)
	if e != nil || len(blocks) != 6 {
		t.Fatalf("%v %d", e, len(blocks))
	}
	r := mr.New(mr.NewSource(8))
	for _, b := range blocks {
		for i := 0; i < 100; i++ {
			if !b.Prefix.Contains(sample(b, r)) {
				t.Fatal("escaped CIDR")
			}
		}
	}
	cached := []Measurement{{IP: "104.16.0.8", Speed: 5}, {IP: "8.8.8.8", Speed: 50}, {IP: "104.16.1.8", Speed: 0}}
	a, _ := makeCandidates(blocks, "history", 10, cached, r)
	if len(a) != 1 || a[0].String() != "104.16.0.8" {
		t.Fatal("cache was not scoped")
	}
	a, _ = makeCandidates(blocks, "fast", 2, nil, r)
	if len(a) != 2 {
		t.Fatal("budget ignored")
	}
	os.WriteFile(file, []byte("104.16.0.0/24\nbad\n"), 0600)
	if _, e = readBlocks(file); e == nil {
		t.Fatal("invalid source accepted")
	}
}
func TestPoolBoundAndCancellation(t *testing.T) {
	var active, peak atomic.Int64
	c := cfg()
	c.Workers = 4
	ips := make([]netip.Addr, 40)
	for i := range ips {
		ips[i] = netip.AddrFrom4([4]byte{104, 16, 0, byte(i)})
	}
	ctx, cancel := context.WithTimeout(context.Background(), 50*time.Millisecond)
	defer cancel()
	start := time.Now()
	_, _ = scan(ctx, ips, c, func(ctx context.Context, _ string, _ int, _ time.Duration) (time.Duration, error) {
		a := active.Add(1)
		defer active.Add(-1)
		for {
			p := peak.Load()
			if a <= p || peak.CompareAndSwap(p, a) {
				break
			}
		}
		select {
		case <-ctx.Done():
			return 0, ctx.Err()
		case <-time.After(20 * time.Millisecond):
			return 0, errors.New("timeout")
		}
	})
	if peak.Load() > 4 || active.Load() != 0 || time.Since(start) > time.Second {
		t.Fatal("pool leak or concurrency exceeded")
	}
}
func TestHTTPStatusTLSAndSerialMeasurement(t *testing.T) {
	c := cfg()
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path == "/bad" {
			w.WriteHeader(403)
			return
		}
		w.Header().Set("CF-Ray", "test-HKG")
		w.Header().Set("Content-Type", "application/octet-stream")
		if r.Method == "HEAD" {
			return
		}
		block := make([]byte, 32*1024)
		for i := 0; i < 200; i++ {
			if _, e := w.Write(block); e != nil {
				return
			}
			w.(http.Flusher).Flush()
			time.Sleep(10 * time.Millisecond)
		}
	}))
	defer server.Close()
	_, port, _ := net.SplitHostPort(server.Listener.Addr().String())
	fmt.Sscan(port, &c.Port)
	c.URL = server.URL + "/file"
	m := Measurement{IP: "127.0.0.1", State: "tcp_pass"}
	h := head(context.Background(), m, c)
	if h.State != "http_pass" || h.Region != "HKG" {
		t.Fatalf("HEAD: %+v", h)
	}
	d := download(context.Background(), h, c)
	if d.State != "verified" || d.Speed <= 0 || d.Seconds < 0.8 || d.Seconds > 1.5 {
		t.Fatalf("download: %+v", d)
	}
	c.URL = server.URL + "/bad"
	h = head(context.Background(), m, c)
	if h.State == "http_pass" || !strings.Contains(h.Error, "403") {
		t.Fatal("bad status accepted")
	}
	tls := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {}))
	defer tls.Close()
	_, port, _ = net.SplitHostPort(tls.Listener.Addr().String())
	fmt.Sscan(port, &c.Port)
	c.URL = tls.URL
	if head(context.Background(), m, c).State == "http_pass" {
		t.Fatal("untrusted TLS accepted")
	}
}
func TestCSVAndCache(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "result.csv")
	if e := writeCSV(p, nil); e != nil {
		t.Fatal(e)
	}
	b, _ := os.ReadFile(p)
	if len(strings.Split(strings.TrimSpace(string(b)), "\n")) != 1 {
		t.Fatal("empty run has invented results")
	}
	if e := writeCSV(p, []Measurement{{IP: "104.16.1.2", Sent: 8, Received: 8, Speed: 1.25}}); e != nil {
		t.Fatal(e)
	}
	cache := Cache{1, time.Now().Add(-8 * 24 * time.Hour), []Measurement{{IP: "104.16.1.2", Speed: 3}}}
	j, _ := json.Marshal(cache)
	p = filepath.Join(dir, "cache.json")
	os.WriteFile(p, j, 0600)
	if len(loadCache(p).Results) != 0 {
		t.Fatal("expired cache used")
	}
}

func TestHEADFallbackAndDiverseQueue(t *testing.T) {
	c := cfg()
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Method == "HEAD" {
			w.WriteHeader(405)
			return
		}
		if r.Header.Get("Range") != "bytes=0-0" {
			t.Error("missing bounded range request")
		}
		w.WriteHeader(206)
		_, _ = w.Write([]byte("x"))
	}))
	defer server.Close()
	_, port, _ := net.SplitHostPort(server.Listener.Addr().String())
	fmt.Sscan(port, &c.Port)
	c.URL = server.URL
	if m := head(context.Background(), Measurement{IP: "127.0.0.1"}, c); m.State != "http_pass" {
		t.Fatalf("GET-only endpoint rejected: %+v", m)
	}
	in := []Measurement{{IP: "104.16.1.2"}, {IP: "104.16.1.3"}, {IP: "104.16.1.4"}, {IP: "104.17.1.8"}, {IP: "172.67.2.9"}}
	out := diverseQueue(in, 3)
	if len(out) != 3 || out[1].IP != "104.17.1.8" || out[2].IP != "172.67.2.9" {
		t.Fatal("download shortlist lost subnet diversity")
	}
}

func TestStratifiedSourceCoverage(t *testing.T) {
	file := filepath.Join(t.TempDir(), "ip.txt")
	os.WriteFile(file, []byte("104.16.0.0/16\n172.67.0.0/24\n"), 0600)
	blocks, e := readBlocks(file)
	if e != nil {
		t.Fatal(e)
	}
	for seed := int64(0); seed < 100; seed++ {
		ips, _ := makeCandidates(blocks, "fast", 2, nil, mr.New(mr.NewSource(seed)))
		if len(ips) != 2 || ips[0].As4()[0] == ips[1].As4()[0] {
			t.Fatal("large /16 consumed entire budget")
		}
	}
	os.WriteFile(file, []byte("10.0.0.0/8\n"), 0600)
	if _, e := readBlocks(file); e == nil {
		t.Fatal("private address accepted as public CDN source")
	}
}

func TestAdvisoryPreflightCannotDiscardWorkingGET(t *testing.T) {
	c := cfg()
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get("User-Agent") != upstreamUserAgent {
			w.WriteHeader(403)
			return
		}
		if r.Method == http.MethodHead {
			w.WriteHeader(403)
			return
		}
		if r.URL.Path == "/redirect" {
			http.Redirect(w, r, "/file", 302)
			return
		}
		w.Header().Set("Content-Type", "application/octet-stream")
		w.Header().Set("CF-Ray", "regression-HKG")
		for i := 0; i < 150; i++ {
			if _, e := w.Write(make([]byte, 8192)); e != nil {
				return
			}
			w.(http.Flusher).Flush()
			time.Sleep(10 * time.Millisecond)
		}
	}))
	defer server.Close()
	_, port, _ := net.SplitHostPort(server.Listener.Addr().String())
	fmt.Sscan(port, &c.Port)
	c.URL = server.URL + "/redirect"
	input := Measurement{IP: "127.0.0.1", Sent: 8, Received: 8, Latency: 20, State: "tcp_pass"}
	candidates, passed := preflight(context.Background(), []Measurement{input}, c)
	if passed != 0 || len(candidates) != 1 || !strings.Contains(candidates[0].Error, "403") {
		t.Fatalf("HEAD rejection lost usable candidate: %+v", candidates)
	}
	m := download(context.Background(), candidates[0], c)
	if m.State != "verified" || m.Error != "" || m.Speed <= 0 || m.Region != "HKG" {
		t.Fatalf("valid GET discarded after failed HEAD: %+v", m)
	}
}

func TestActualGET403StillFails(t *testing.T) {
	c := cfg()
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) { w.WriteHeader(403) }))
	defer server.Close()
	_, port, _ := net.SplitHostPort(server.Listener.Addr().String())
	fmt.Sscan(port, &c.Port)
	c.URL = server.URL
	m := download(context.Background(), Measurement{IP: "127.0.0.1", State: "http_pass", Speed: 99}, c)
	if m.State == "verified" || m.Speed != 0 || !strings.Contains(m.Error, "403") {
		t.Fatalf("real rejection was treated as success: %+v", m)
	}
}

func TestStageOutcomes(t *testing.T) {
	outcome, msg := resultOutcome(2531, 0, 50, 50, 0, 0, []Measurement{{Error: "HTTP 403"}})
	if outcome != "download_failed" || !strings.Contains(msg, "2531") || !strings.Contains(msg, "403") {
		t.Fatal("download failures presented as no TCP candidate")
	}
	outcome, _ = resultOutcome(0, 0, 0, 0, 0, 0, nil)
	if outcome != "tcp_empty" {
		t.Fatal(outcome)
	}
	outcome, _ = resultOutcome(20, 5, 10, 5, 0, 5, nil)
	if outcome != "speed_filtered" {
		t.Fatal(outcome)
	}
	outcome, _ = resultOutcome(20, 5, 10, 5, 2, 0, nil)
	if outcome != "success" {
		t.Fatal(outcome)
	}
}
func TestSyntheticTimeoutWorkReduction(t *testing.T) {
	c := cfg()
	c.Workers = 8
	ips := make([]netip.Addr, 64)
	for i := range ips {
		ips[i] = netip.AddrFrom4([4]byte{104, 16, 0, byte(i)})
	}
	dial := func(context.Context, string, int, time.Duration) (time.Duration, error) {
		time.Sleep(2 * time.Millisecond)
		return 0, errors.New("timeout")
	}
	start := time.Now()
	_, attempts := scan(context.Background(), ips, c, dial)
	duration := time.Since(start)
	if attempts != 64 {
		t.Fatalf("expected 64 not %d", attempts)
	}
	t.Logf("SYNTHETIC 64 timeout candidates, workers=8: original scheduled attempts=512; new actual attempts=%d; duration=%v. 8x fewer timeout waits, not a claim of 8x internet speedup.", attempts, duration)
}
