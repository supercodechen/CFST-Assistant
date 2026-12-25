// CFST Fast is a separately implemented, standard-library-only engine.
// It retains CFST's familiar flags, but reports staged measurements as JSONL.
package main

import (
	"bufio"
	"context"
	"crypto/rand"
	"encoding/binary"
	"encoding/csv"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"math"
	mr "math/rand"
	"net"
	"net/http"
	"net/netip"
	"net/url"
	"os"
	"os/signal"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

// Keep the public test endpoint compatible with the upstream client's HTTP
// profile. Some endpoints reject a custom tool User-Agent before redirecting.
const upstreamUserAgent = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_12_6) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/98.0.4758.80 Safari/537.36"
const engineVersion = "2.0.1"

type Config struct {
	Input, Output, URL, Mode, History                                   string
	Workers, Probes, Port, DownloadN, Seconds, Budget, Timeout, Display int
	MaxLatency, MaxLoss, MinSpeed                                       float64
	NoDownload                                                          bool
}
type Measurement struct {
	IP       string  `json:"ip"`
	Sent     int     `json:"sent"`
	Received int     `json:"received"`
	Loss     float64 `json:"loss"`
	Latency  float64 `json:"latency"`
	Jitter   float64 `json:"jitter"`
	Speed    float64 `json:"speed"`
	Region   string  `json:"region"`
	Bytes    int64   `json:"bytes"`
	Seconds  float64 `json:"seconds"`
	State    string  `json:"state"`
	Error    string  `json:"error,omitempty"`
}
type Cache struct {
	Version int           `json:"version"`
	Updated time.Time     `json:"updated"`
	Results []Measurement `json:"results"`
}

var eventMu sync.Mutex

func emit(kind string, data map[string]any) {
	eventMu.Lock()
	defer eventMu.Unlock()
	data["type"] = kind
	_ = json.NewEncoder(os.Stdout).Encode(data)
}
func main() {
	var c Config
	var refresh, help bool
	flag.StringVar(&c.Input, "f", "ip.txt", "IP/CIDR file")
	flag.StringVar(&c.Output, "o", "result-first.csv", "CSV output")
	flag.IntVar(&c.Workers, "n", 100, "bounded goroutine workers")
	flag.IntVar(&c.Probes, "t", 8, "probes per qualified IP")
	flag.IntVar(&c.Port, "tp", 443, "target port")
	flag.Float64Var(&c.MaxLatency, "tl", 60, "maximum mean TCP delay in ms")
	flag.Float64Var(&c.MaxLoss, "tlr", 0, "maximum failed TCP probe ratio, 0..1")
	flag.IntVar(&c.DownloadN, "dn", 10, "maximum successful downloads")
	flag.IntVar(&c.Seconds, "dt", 10, "download duration per IP in seconds")
	flag.Float64Var(&c.MinSpeed, "sl", 0, "minimum speed in MiB/s (CFST label MB/s)")
	flag.IntVar(&c.Display, "p", 10, "console display compatibility flag")
	flag.StringVar(&c.URL, "url", "https://cf.xiu2.xyz/url", "HTTP/HTTPS download URL")
	flag.StringVar(&c.Mode, "mode", "fast", "fast | full | history")
	flag.IntVar(&c.Budget, "budget", 2048, "broad exploration budget in fast mode")
	flag.IntVar(&c.Timeout, "timeout", 1000, "TCP connect timeout in ms")
	flag.StringVar(&c.History, "history", "", "local cache path")
	flag.BoolVar(&refresh, "refresh", false, "refresh official Cloudflare IPv4 ranges into -f")
	flag.BoolVar(&help, "h", false, "show help")
	flag.BoolVar(&c.NoDownload, "dd", false, "TCP-only diagnostic; no download recommendation")
	flag.Parse()
	if help {
		fmt.Println("CFST Fast " + engineVersion + " · upstream HTTP compatibility / advisory preflight / staged diagnostics")
		flag.PrintDefaults()
		return
	}
	ctx, cancel := signal.NotifyContext(context.Background(), os.Interrupt)
	defer cancel()
	if refresh {
		if err := refreshSource(ctx, c.Input); err != nil {
			emit("error", map[string]any{"message": err.Error()})
			os.Exit(1)
		}
		emit("done", map[string]any{"message": "已更新 Cloudflare 官方 IPv4 网段", "source": "https://www.cloudflare.com/ips-v4", "path": c.Input})
		return
	}
	if err := validate(c); err != nil {
		emit("error", map[string]any{"message": err.Error()})
		os.Exit(1)
	}
	if err := run(ctx, c); err != nil {
		emit("error", map[string]any{"message": err.Error()})
		os.Exit(1)
	}
}
func validate(c Config) error {
	if c.Workers < 1 || c.Workers > 1000 || c.Probes < 1 || c.Probes > 100 || c.Port < 1 || c.Port > 65535 || c.DownloadN < 1 || c.DownloadN > 1000 || c.Seconds < 1 || c.Seconds > 600 || c.Timeout < 100 || c.Timeout > 10000 || c.Budget < 1 || c.Budget > 100000 || c.MaxLoss < 0 || c.MaxLoss > 1 || c.MaxLatency <= 0 || c.MinSpeed < 0 {
		return errors.New("参数超出有效范围")
	}
	if c.Mode != "fast" && c.Mode != "full" && c.Mode != "history" {
		return errors.New("未知测速模式")
	}
	for _, f := range []float64{c.MaxLoss, c.MaxLatency, c.MinSpeed} {
		if math.IsNaN(f) || math.IsInf(f, 0) {
			return errors.New("参数不能为 NaN 或 Infinity")
		}
	}
	u, e := url.Parse(c.URL)
	if e != nil || u.Hostname() == "" || (u.Scheme != "http" && u.Scheme != "https") || u.User != nil {
		return errors.New("需要有效 HTTP/HTTPS 测试地址")
	}
	return nil
}
func rng() *mr.Rand {
	var seed [8]byte
	_, _ = rand.Read(seed[:])
	return mr.New(mr.NewSource(int64(binary.LittleEndian.Uint64(seed[:]))))
}

// Prefix blocks rather than all 1.5M addresses are enumerated. Overlaps dedupe.
type Block struct {
	Prefix netip.Prefix
	Addr   netip.Addr
}

func readBlocks(path string) ([]Block, error) {
	f, e := os.Open(path)
	if e != nil {
		return nil, e
	}
	defer f.Close()
	scanner := bufio.NewScanner(f)
	var blocks []Block
	seen := map[string]bool{}
	lineNo := 0
	add := func(b Block) {
		k := b.Prefix.String()
		if !seen[k] {
			seen[k] = true
			blocks = append(blocks, b)
		}
	}
	for scanner.Scan() {
		lineNo++
		s := strings.TrimSpace(strings.TrimPrefix(scanner.Text(), "\ufeff"))
		s = strings.TrimSpace(strings.SplitN(s, "#", 2)[0])
		if s == "" {
			continue
		}
		if a, e := netip.ParseAddr(s); e == nil {
			if !a.IsGlobalUnicast() || a.IsPrivate() {
				return nil, fmt.Errorf("第 %d 行不是公网地址", lineNo)
			}
			add(Block{netip.PrefixFrom(a, a.BitLen()), a})
			continue
		}
		p, e := netip.ParsePrefix(s)
		if e != nil || !p.Addr().IsGlobalUnicast() || p.Addr().IsPrivate() {
			return nil, fmt.Errorf("第 %d 行不是有效公网 CIDR", lineNo)
		}
		p = p.Masked()
		if p.Addr().Is4() && p.Bits() < 24 {
			count := 1 << uint(24-p.Bits())
			if len(blocks)+count > 100000 {
				return nil, errors.New("候选子网过多，请缩小输入范围")
			}
			b := p.Addr().As4()
			start := binary.BigEndian.Uint32(b[:])
			for i := 0; i < count; i++ {
				var v [4]byte
				binary.BigEndian.PutUint32(v[:], start+uint32(i)*256)
				a := netip.AddrFrom4(v)
				add(Block{netip.PrefixFrom(a, 24), a})
			}
		} else {
			add(Block{p, p.Addr()})
		}
	}
	if e := scanner.Err(); e != nil {
		return nil, e
	}
	if len(blocks) == 0 {
		return nil, errors.New("IP 文件为空")
	}
	return blocks, nil
}
func sample(b Block, r *mr.Rand) netip.Addr {
	if b.Prefix.Addr().Is4() {
		v := b.Prefix.Masked().Addr().As4()
		bits := 32 - b.Prefix.Bits()
		if bits == 0 {
			return b.Addr
		}
		n := uint32(1) << uint(bits)
		start := binary.BigEndian.Uint32(v[:])
		binary.BigEndian.PutUint32(v[:], start+uint32(r.Intn(int(n))))
		return netip.AddrFrom4(v)
	}
	v := b.Prefix.Masked().Addr().As16()
	for bit := b.Prefix.Bits(); bit < 128; bit++ {
		if r.Intn(2) == 1 {
			v[bit/8] |= 1 << uint(7-bit%8)
		}
	}
	return netip.AddrFrom16(v)
}
func makeCandidates(blocks []Block, mode string, budget int, cache []Measurement, r *mr.Rand) ([]netip.Addr, int) {
	var out []netip.Addr
	seen := map[netip.Addr]bool{}
	add := func(a netip.Addr) {
		if !seen[a] {
			seen[a] = true
			out = append(out, a)
		}
	}
	// Histories are hints only, constrained to current source. Never re-use their measurements.
	for _, m := range cache {
		a, e := netip.ParseAddr(m.IP)
		if e != nil || m.Speed <= 0 {
			continue
		}
		for _, b := range blocks {
			if b.Prefix.Contains(a) {
				add(a)
				break
			}
		}
		if len(out) >= 64 {
			break
		}
	}
	if mode == "history" {
		return out, len(blocks)
	}
	shuffled := append([]Block(nil), blocks...)
	r.Shuffle(len(shuffled), func(i, j int) { shuffled[i], shuffled[j] = shuffled[j], shuffled[i] })
	if mode == "fast" && len(shuffled) > budget {
		// Round-robin across randomized /16 groups prevents a large range from
		// consuming every exploration slot; a second shuffle preserves fair order.
		groups := map[string][]Block{}
		var keys []string
		for _, b := range shuffled {
			bits := 16
			if b.Addr.Is6() {
				bits = 32
			}
			k := netip.PrefixFrom(b.Addr, bits).Masked().String()
			if _, ok := groups[k]; !ok {
				keys = append(keys, k)
			}
			groups[k] = append(groups[k], b)
		}
		r.Shuffle(len(keys), func(i, j int) { keys[i], keys[j] = keys[j], keys[i] })
		var selected []Block
		for round := 0; len(selected) < budget; round++ {
			for _, k := range keys {
				if round < len(groups[k]) {
					selected = append(selected, groups[k][round])
					if len(selected) == budget {
						break
					}
				}
			}
		}
		shuffled = selected
	}
	for _, b := range shuffled {
		add(sample(b, r))
	}
	return out, len(blocks)
}
func loadCache(path string) Cache {
	var c Cache
	info, err := os.Stat(path)
	if err != nil || info.Size() > 1024*1024 {
		return Cache{}
	}
	data, e := os.ReadFile(path)
	if e == nil && len(data) < 1024*1024 {
		if json.Unmarshal(data, &c) != nil {
			return Cache{}
		}
	}
	if c.Version != 1 || time.Since(c.Updated) > 7*24*time.Hour || c.Updated.After(time.Now().Add(time.Hour)) {
		return Cache{}
	}
	return c
}

type DialFunc func(context.Context, string, int, time.Duration) (time.Duration, error)

func realDial(ctx context.Context, ip string, port int, timeout time.Duration) (time.Duration, error) {
	start := time.Now()
	conn, e := (&net.Dialer{Timeout: timeout}).DialContext(ctx, "tcp", net.JoinHostPort(ip, strconv.Itoa(port)))
	if e != nil {
		return 0, e
	}
	_ = conn.Close()
	return time.Since(start), nil
}
func probe(ctx context.Context, ip string, c Config, dial DialFunc) (Measurement, int) {
	m := Measurement{IP: ip, State: "rejected"}
	sum := 0.0
	var delays []float64
	failed := 0
	for i := 0; i < c.Probes; i++ {
		if ctx.Err() != nil {
			return m, i
		}
		d, e := dial(ctx, ip, c.Port, time.Duration(c.Timeout)*time.Millisecond)
		m.Sent++
		if e != nil {
			failed++
		} else {
			m.Received++
			ms := float64(d) / float64(time.Millisecond)
			sum += ms
			delays = append(delays, ms)
		}
		// Even if all remaining samples succeed at 0ms, these candidates cannot pass.
		if float64(failed)/float64(c.Probes) > c.MaxLoss+1e-12 || sum/float64(c.Probes-failed) > c.MaxLatency {
			return m, m.Sent
		}
	}
	if m.Received == 0 {
		return m, m.Sent
	}
	m.Loss = float64(failed) / float64(c.Probes)
	m.Latency = sum / float64(m.Received)
	for _, d := range delays {
		m.Jitter += (d - m.Latency) * (d - m.Latency)
	}
	m.Jitter = math.Sqrt(m.Jitter / float64(len(delays)))
	if m.Loss <= c.MaxLoss+1e-12 && m.Latency <= c.MaxLatency {
		m.State = "tcp_pass"
	}
	return m, m.Sent
}
func scan(ctx context.Context, ips []netip.Addr, c Config, dial DialFunc) ([]Measurement, int64) {
	jobs := make(chan netip.Addr)
	out := make(chan Measurement)
	var wg sync.WaitGroup
	var done, attempts atomic.Int64
	workers := min(c.Workers, len(ips))
	for i := 0; i < workers; i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			for ip := range jobs {
				m, n := probe(ctx, ip.String(), c, dial)
				attempts.Add(int64(n))
				if m.State == "tcp_pass" {
					select {
					case out <- m:
					case <-ctx.Done():
						return
					}
				}
				done.Add(1)
			}
		}()
	}
	go func() {
		defer close(jobs)
		for _, ip := range ips {
			select {
			case jobs <- ip:
			case <-ctx.Done():
				return
			}
		}
	}()
	go func() { wg.Wait(); close(out) }()
	ticker := time.NewTicker(250 * time.Millisecond)
	defer ticker.Stop()
	var passed []Measurement
	for {
		select {
		case m, ok := <-out:
			if !ok {
				emit("progress", map[string]any{"stage": "tcp", "done": done.Load(), "total": len(ips), "passed": len(passed), "attempts": attempts.Load()})
				sort.Slice(passed, func(i, j int) bool { return passed[i].Latency < passed[j].Latency })
				return passed, attempts.Load()
			}
			passed = append(passed, m)
		case <-ticker.C:
			emit("progress", map[string]any{"stage": "tcp", "done": done.Load(), "total": len(ips), "passed": len(passed), "attempts": attempts.Load()})
		}
	}
}
func transport(ip string, c Config) *http.Transport {
	// The HTTP operation has its own context deadline. Do not silently apply
	// TCP's 1s timeout or a hard-coded 3s TLS limit to the whole download path.
	return &http.Transport{Proxy: nil, DisableCompression: true, ForceAttemptHTTP2: false, MaxIdleConns: 1,
		DialContext: func(ctx context.Context, network, address string) (net.Conn, error) {
			return (&net.Dialer{}).DialContext(ctx, network, net.JoinHostPort(ip, strconv.Itoa(c.Port)))
		}}
}
func clientFor(ip string, c Config) (*http.Client, *http.Transport) {
	t := transport(ip, c)
	return &http.Client{Transport: t, CheckRedirect: func(r *http.Request, via []*http.Request) error {
		if len(via) > 10 {
			return errors.New("重定向超过 10 次")
		}
		if len(via) > 0 && via[0].URL.String() == "https://cf.xiu2.xyz/url" && r.Header.Get("Referer") == "https://cf.xiu2.xyz/url" {
			r.Header.Del("Referer")
		}
		return nil
	}}, t
}
func region(h http.Header) string {
	ray := h.Get("CF-Ray")
	if i := strings.LastIndexByte(ray, '-'); i >= 0 && len(ray[i+1:]) == 3 {
		return strings.ToUpper(ray[i+1:])
	}
	return "—"
}
func head(ctx context.Context, m Measurement, c Config) Measurement {
	client, tr := clientFor(m.IP, c)
	defer tr.CloseIdleConnections()
	ctx, cancel := context.WithTimeout(ctx, 4*time.Second)
	defer cancel()
	req, e := http.NewRequestWithContext(ctx, http.MethodHead, c.URL, nil)
	if e != nil {
		m.Error = e.Error()
		return m
	}
	req.Header.Set("User-Agent", upstreamUserAgent)
	resp, e := client.Do(req)
	if e != nil {
		m.Error = e.Error()
		return m
	}
	if resp.StatusCode == 405 || resp.StatusCode == 501 {
		_ = resp.Body.Close()
		req, e = http.NewRequestWithContext(ctx, http.MethodGet, c.URL, nil)
		if e != nil {
			m.Error = e.Error()
			return m
		}
		req.Header.Set("Range", "bytes=0-0")
		req.Header.Set("User-Agent", upstreamUserAgent)
		resp, e = client.Do(req)
		if e != nil {
			m.Error = e.Error()
			return m
		}
	}
	defer resp.Body.Close()
	if resp.StatusCode != 200 && resp.StatusCode != 206 {
		m.Error = fmt.Sprintf("HTTP %d", resp.StatusCode)
		return m
	}
	m.Region = region(resp.Header)
	m.State = "http_pass"
	return m
}
func preflight(ctx context.Context, ms []Measurement, c Config) ([]Measurement, int) {
	if len(ms) == 0 {
		return nil, 0
	}
	jobs := make(chan Measurement)
	out := make(chan Measurement)
	var wg sync.WaitGroup
	var done atomic.Int64
	for i := 0; i < min(8, len(ms)); i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			for m := range jobs {
				m = head(ctx, m, c)
				if m.State != "http_pass" {
					emit("diagnostic", map[string]any{"stage": "http", "ip": m.IP, "message": m.Error})
				}
				out <- m
				done.Add(1)
			}
		}()
	}
	go func() {
		defer close(jobs)
		for _, m := range ms {
			if ctx.Err() != nil {
				return
			}
			jobs <- m
		}
	}()
	go func() { wg.Wait(); close(out) }()
	var passed, unconfirmed []Measurement
	for m := range out {
		if m.State == "http_pass" {
			passed = append(passed, m)
		} else {
			// HEAD may be forbidden while normal GET is allowed. A preflight
			// warning cannot establish that an IP is unusable for downloading.
			unconfirmed = append(unconfirmed, m)
		}
		emit("progress", map[string]any{"stage": "http", "done": done.Load(), "total": len(ms), "passed": len(passed)})
	}
	sort.Slice(passed, func(i, j int) bool { return passed[i].Latency < passed[j].Latency })
	sort.Slice(unconfirmed, func(i, j int) bool { return unconfirmed[i].Latency < unconfirmed[j].Latency })
	return append(passed, unconfirmed...), len(passed)
}
func download(ctx context.Context, m Measurement, c Config) Measurement {
	// A warning from advisory HEAD must not poison a later successful GET.
	m.Error = ""
	m.State = "download_pending"
	m.Speed = 0
	m.Bytes = 0
	m.Seconds = 0
	client, tr := clientFor(m.IP, c)
	defer tr.CloseIdleConnections()
	duration := time.Duration(c.Seconds) * time.Second
	ctx, cancel := context.WithTimeout(ctx, duration+5*time.Second)
	defer cancel()
	req, e := http.NewRequestWithContext(ctx, http.MethodGet, c.URL, nil)
	if e != nil {
		m.Error = e.Error()
		return m
	}
	req.Header.Set("User-Agent", upstreamUserAgent)
	req.Header.Set("Accept-Encoding", "identity")
	resp, e := client.Do(req)
	if e != nil {
		m.Error = e.Error()
		return m
	}
	defer resp.Body.Close()
	if resp.StatusCode != 200 {
		m.Error = fmt.Sprintf("HTTP %d", resp.StatusCode)
		return m
	}
	ct := strings.ToLower(resp.Header.Get("Content-Type"))
	if strings.Contains(ct, "text/html") || strings.Contains(ct, "application/json") {
		m.Error = "测试地址返回网页或 JSON，请使用可下载的大文件"
		return m
	}
	m.Region = region(resp.Header)
	start := time.Now()
	warm := min(500*time.Millisecond, duration/5)
	var measured int64
	var measuredAt time.Time
	bodyTimer := time.AfterFunc(duration, func() { _ = resp.Body.Close() })
	defer bodyTimer.Stop()
	buf := make([]byte, 64*1024)
	for {
		n, err := resp.Body.Read(buf)
		now := time.Now()
		m.Bytes += int64(n)
		if now.Sub(start) >= warm {
			if measuredAt.IsZero() {
				measuredAt = now
			} else {
				measured += int64(n)
			}
		}
		if err != nil {
			if !errors.Is(err, io.EOF) && now.Sub(start) < duration-100*time.Millisecond && ctx.Err() == nil {
				m.Error = err.Error()
			}
			break
		}
		if now.Sub(start) >= duration {
			break
		}
	}
	m.Seconds = time.Since(start).Seconds()
	span := time.Since(measuredAt)
	if ctx.Err() != nil {
		m.Error = ctx.Err().Error()
		return m
	}
	if m.Error != "" {
		return m
	}
	if measuredAt.IsZero() || span < min(time.Second, duration/3) || measured <= 0 {
		m.Error = "文件过小或响应不足，无法形成稳定测速样本"
		return m
	}
	m.Speed = float64(measured) / span.Seconds() / 1024 / 1024
	if m.Speed < c.MinSpeed {
		m.State = "below_speed"
	} else {
		m.State = "verified"
	}
	return m
}
func atomicWrite(path string, data []byte) error {
	if e := os.MkdirAll(filepath.Dir(path), 0755); e != nil {
		return e
	}
	tmp, e := os.CreateTemp(filepath.Dir(path), ".cfst-*")
	if e != nil {
		return e
	}
	name := tmp.Name()
	defer os.Remove(name)
	if _, e = tmp.Write(data); e != nil {
		tmp.Close()
		return e
	}
	if e = tmp.Close(); e != nil {
		return e
	}
	return os.Rename(name, path)
}
func writeCSV(path string, ms []Measurement) error {
	var b strings.Builder
	w := csv.NewWriter(&b)
	_ = w.Write([]string{"IP 地址", "已发送", "已接收", "丢包率", "平均延迟", "下载速度(MB/s)", "地区码"})
	for _, m := range ms {
		_ = w.Write([]string{m.IP, strconv.Itoa(m.Sent), strconv.Itoa(m.Received), fmt.Sprintf("%.4f", m.Loss), fmt.Sprintf("%.2f", m.Latency), fmt.Sprintf("%.3f", m.Speed), m.Region})
	}
	w.Flush()
	if w.Error() != nil {
		return w.Error()
	}
	return atomicWrite(path, []byte("\ufeff"+b.String()))
}
func run(ctx context.Context, c Config) error {
	start := time.Now()
	blocks, e := readBlocks(c.Input)
	if e != nil {
		return e
	}
	cache := loadCache(c.History)
	ips, all := makeCandidates(blocks, c.Mode, c.Budget, cache.Results, rng())
	if len(ips) == 0 {
		return errors.New("没有最近 7 天的成功记录，请先运行快速探索或完整扫描")
	}
	if len(ips) > 100000 {
		return errors.New("候选超过安全上限")
	}
	emit("source", map[string]any{"message": "候选来自本地 IP 网段及近期成功记录；全部重新实测", "candidates": len(ips), "blocks": all, "mode": c.Mode, "workers": c.Workers})
	passed, attempts := scan(ctx, ips, c, realDial)
	if ctx.Err() != nil {
		return ctx.Err()
	}
	emit("stage", map[string]any{"stage": "tcp_done", "seconds": time.Since(start).Seconds(), "passed": len(passed), "attempts": attempts, "full_attempts": len(ips) * c.Probes})
	// Extra probes explore neighbours of good blocks, with the same full qualification.
	if c.Mode == "fast" && len(passed) > 0 {
		var extra []netip.Addr
		seen := map[netip.Addr]bool{}
		for _, a := range ips {
			seen[a] = true
		}
		random := rng()
		for _, m := range passed[:min(32, len(passed))] {
			a, _ := netip.ParseAddr(m.IP)
			if !a.Is4() {
				continue
			}
			p := netip.PrefixFrom(a, 24).Masked()
			// Only explore the entire /24 when that /24 is inside the supplied source.
			allowed := false
			for _, b := range blocks {
				if b.Prefix.Bits() <= 24 && b.Prefix.Contains(a) {
					allowed = true
					break
				}
			}
			if !allowed {
				continue
			}
			for i := 0; i < 3; i++ {
				v := sample(Block{p, p.Addr()}, random)
				if !seen[v] {
					seen[v] = true
					extra = append(extra, v)
				}
			}
		}
		if len(extra) > 0 {
			emit("stage", map[string]any{"stage": "refine", "message": "对优秀 /24 子网补充随机候选，重新完成所有探测", "candidates": len(extra)})
			more, n := scan(ctx, extra, c, realDial)
			attempts += n
			passed = append(passed, more...)
			sort.Slice(passed, func(i, j int) bool { return passed[i].Latency < passed[j].Latency })
		}
	}
	if ctx.Err() != nil {
		return ctx.Err()
	}
	// Store TCP-only candidates separately. No untested zero-speed row is a winner.
	if e := writeCSV(filepath.Join(filepath.Dir(c.Output), "tcp-qualified.csv"), passed); e != nil {
		return e
	}
	if c.NoDownload {
		if e := writeCSV(c.Output, passed); e != nil {
			return e
		}
		emit("done", map[string]any{"count": len(passed), "seconds": time.Since(start).Seconds(), "attempts": attempts, "message": "TCP-only diagnostic, not download verified"})
		return nil
	}
	queue := diverseQueue(passed, max(30, c.DownloadN*5))
	emit("stage", map[string]any{"stage": "http", "message": "HTTP 预检仅作参考；预检失败仍以实际 GET 下载验证为准", "total": len(queue)})
	usable, httpPassed := preflight(ctx, queue, c)
	if ctx.Err() != nil {
		return ctx.Err()
	}
	var confirmed []Measurement
	var failures []Measurement
	downloadAttempts := 0
	belowSpeed := 0
	var bytes int64
	for i, m := range usable {
		if len(confirmed) >= c.DownloadN || ctx.Err() != nil {
			break
		}
		emit("progress", map[string]any{"stage": "download", "done": i, "total": min(len(usable), c.DownloadN), "ip": m.IP, "passed": len(confirmed)})
		m = download(ctx, m, c)
		downloadAttempts++
		bytes += m.Bytes
		if m.State == "verified" && m.Speed > 0 {
			confirmed = append(confirmed, m)
			emit("result", map[string]any{"result": m})
		} else {
			if m.State == "below_speed" {
				belowSpeed++
				m.Error = fmt.Sprintf("实测 %.3f MB/s 低于速度下限 %.3f MB/s", m.Speed, c.MinSpeed)
			}
			failures = append(failures, m)
			emit("diagnostic", map[string]any{"stage": "download", "ip": m.IP, "message": m.Error, "state": m.State})
		}
	}
	if ctx.Err() != nil {
		return ctx.Err()
	}
	sort.Slice(confirmed, func(i, j int) bool { return confirmed[i].Speed > confirmed[j].Speed })
	if e := writeCSV(c.Output, confirmed); e != nil {
		return e
	}
	outcome, message := resultOutcome(len(passed), httpPassed, len(queue), downloadAttempts, len(confirmed), belowSpeed, failures)
	data, _ := json.MarshalIndent(map[string]any{"version": engineVersion, "mode": c.Mode, "created": time.Now(), "seconds": time.Since(start).Seconds(), "attempts": attempts, "download_bytes": bytes, "results": confirmed, "tcp_passed": len(passed), "http_checked": len(queue), "http_passed": httpPassed, "download_attempts": downloadAttempts, "failures": failures, "outcome": outcome, "message": message}, "", "  ")
	if e := atomicWrite(filepath.Join(filepath.Dir(c.Output), "run-summary.json"), data); e != nil {
		return e
	}
	if c.History != "" && len(confirmed) > 0 {
		data, _ := json.Marshal(Cache{1, time.Now(), confirmed})
		if e := atomicWrite(c.History, data); e != nil {
			emit("diagnostic", map[string]any{"message": "缓存保存失败: " + e.Error()})
		}
	}
	emit("done", map[string]any{"count": len(confirmed), "seconds": time.Since(start).Seconds(), "bytes": bytes, "path": c.Output, "message": message, "outcome": outcome, "tcp_passed": len(passed), "http_checked": len(queue), "http_passed": httpPassed, "download_attempts": downloadAttempts})
	return nil
}

func resultOutcome(tcp, httpPassed, httpChecked, attempted, confirmed, below int, failures []Measurement) (string, string) {
	if tcp == 0 {
		return "tcp_empty", "没有 IP 通过本轮 TCP 延迟与失败率筛选；尚未执行下载测试"
	}
	if confirmed > 0 {
		return "success", fmt.Sprintf("TCP 通过 %d 个，HTTP 预检通过 %d/%d 个，实际下载测试 %d 个，下载达标 %d 个", tcp, httpPassed, httpChecked, attempted, confirmed)
	}
	if below > 0 && below == attempted {
		return "speed_filtered", fmt.Sprintf("TCP 通过 %d 个，%d 个 IP 下载成功但均低于设置的速度下限", tcp, below)
	}
	detail := ""
	if len(failures) > 0 {
		detail = failures[0].Error
	}
	return "download_failed", fmt.Sprintf("TCP 已通过 %d 个 IP；实际 GET 下载测试 %d 个，但没有有效下载结果。首个原因：%s", tcp, attempted, detail)
}

// Avoid using the entire download shortlist on neighbouring IPs from one /24.
func diverseQueue(ms []Measurement, limit int) []Measurement {
	var selected, rest []Measurement
	seen := map[string]bool{}
	for _, m := range ms {
		a, e := netip.ParseAddr(m.IP)
		if e != nil {
			continue
		}
		bits := 24
		if a.Is6() {
			bits = 48
		}
		key := netip.PrefixFrom(a, bits).Masked().String()
		if !seen[key] && len(selected) < limit {
			seen[key] = true
			selected = append(selected, m)
		} else {
			rest = append(rest, m)
		}
	}
	for _, m := range rest {
		if len(selected) >= limit {
			break
		}
		selected = append(selected, m)
	}
	return selected
}
func refreshSource(ctx context.Context, path string) error {
	ctx, cancel := context.WithTimeout(ctx, 15*time.Second)
	defer cancel()
	req, _ := http.NewRequestWithContext(ctx, http.MethodGet, "https://www.cloudflare.com/ips-v4", nil)
	resp, e := http.DefaultClient.Do(req)
	if e != nil {
		return e
	}
	defer resp.Body.Close()
	if resp.StatusCode != 200 {
		return fmt.Errorf("官方源 HTTP %d", resp.StatusCode)
	}
	data, e := io.ReadAll(io.LimitReader(resp.Body, 65537))
	if e != nil {
		return e
	}
	if len(data) > 65536 {
		return errors.New("官方源响应过大")
	}
	lines := strings.Fields(string(data))
	if len(lines) < 5 || len(lines) > 200 {
		return errors.New("官方源返回格式异常")
	}
	for _, s := range lines {
		p, e := netip.ParsePrefix(s)
		if e != nil || !p.Addr().Is4() || !p.Addr().IsGlobalUnicast() || p.Bits() < 8 {
			return errors.New("官方源含无效 IPv4 网段")
		}
	}
	// Persist only after validation; retain earlier source in timestamped backup.
	if old, e := os.ReadFile(path); e == nil {
		_ = atomicWrite(path+"."+time.Now().Format("20060102-150405")+".bak", old)
	}
	if e := atomicWrite(path, []byte(strings.Join(lines, "\n")+"\n")); e != nil {
		return e
	}
	meta, _ := json.MarshalIndent(map[string]any{"url": "https://www.cloudflare.com/ips-v4", "fetched_at": time.Now(), "prefixes": len(lines)}, "", "  ")
	return atomicWrite(path+".source.json", meta)
}
