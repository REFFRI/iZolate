// iZolate 2.3.5. Windows-only process ancestry for per-connection route matching.
// Distributed under the same GPL terms as sing-box.
package route

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"
	"unsafe"

	"github.com/sagernet/sing-box/adapter"
	"golang.org/x/sys/windows"
)

type izInstance struct {
	PID         uint32
	Started     uint64
	File, Owner string
}
type izPolicy struct {
	Routes, Independent []string
	Known               []izInstance
	roots, stops        map[string]bool
	instances           map[uint32]izInstance
}

var izFile = os.Getenv("IZOLATE_PROCESS_POLICY")
var izMu sync.Mutex
var izNext time.Time
var izLast os.FileInfo
var izCurrent *izPolicy

func izRead() *izPolicy {
	izMu.Lock()
	defer izMu.Unlock()
	now := time.Now()
	if now.Before(izNext) {
		return izCurrent
	}
	izNext = now.Add(75 * time.Millisecond)
	fi, err := os.Stat(izFile)
	if err != nil {
		return izCurrent
	}
	if izLast != nil && os.SameFile(fi, izLast) && fi.ModTime() == izLast.ModTime() {
		return izCurrent
	}
	data, err := os.ReadFile(izFile)
	var policy izPolicy
	if err != nil || json.Unmarshal(data, &policy) != nil {
		return izCurrent
	}
	policy.roots = make(map[string]bool)
	policy.stops = make(map[string]bool)
	policy.instances = make(map[uint32]izInstance)
	for _, p := range policy.Routes {
		policy.roots[strings.ToLower(p)] = true
	}
	for _, p := range policy.Independent {
		policy.stops[strings.ToLower(p)] = true
	}
	for _, v := range policy.Known {
		policy.instances[v.PID] = v
	}
	izLast, izCurrent = fi, &policy
	return izCurrent
}

func izInspect(pid uint32) (string, uint32, uint64, bool) {
	h, err := windows.OpenProcess(windows.PROCESS_QUERY_LIMITED_INFORMATION, false, pid)
	if err != nil {
		return "", 0, 0, false
	}
	defer windows.CloseHandle(h)
	var created, exit, kernel, user windows.Filetime
	var info windows.PROCESS_BASIC_INFORMATION
	if windows.GetProcessTimes(h, &created, &exit, &kernel, &user) != nil ||
		windows.NtQueryInformationProcess(h, windows.ProcessBasicInformation, unsafe.Pointer(&info), uint32(unsafe.Sizeof(info)), nil) != nil {
		return "", 0, 0, false
	}
	var local [1024]uint16
	size := uint32(len(local))
	buf := local[:]
	err = windows.QueryFullProcessImageName(h, 0, &buf[0], &size)
	if err == windows.ERROR_INSUFFICIENT_BUFFER {
		size = 32768
		buf = make([]uint16, size)
		err = windows.QueryFullProcessImageName(h, 0, &buf[0], &size)
	}
	if err != nil {
		return "", 0, 0, false
	}
	return windows.UTF16ToString(buf[:size]), uint32(info.InheritedFromUniqueProcessId), uint64(created.HighDateTime)<<32 | uint64(created.LowDateTime), true
}

func izolateRoute(p *adapter.ConnectionOwner) string {
	if izFile == "" || p == nil || p.ProcessID <= 4 || p.ProcessPath == "" {
		return ""
	}
	policy := izRead()
	if policy == nil || len(policy.roots) == 0 {
		return ""
	}
	pid := p.ProcessID
	var fallback string
	var childTime uint64
	for depth := 0; depth < 48 && pid > 4; depth++ {
		file, parent, born, ok := izInspect(pid)
		if !ok || (depth > 0 && born > childTime) {
			return fallback
		}
		if depth == 0 && !strings.EqualFold(file, p.ProcessPath) {
			return ""
		}
		key := strings.ToLower(file)
		if depth > 0 {
			switch filepath.Base(key) {
			case "explorer.exe", "services.exe", "svchost.exe", "wininit.exe", "winlogon.exe", "sihost.exe", "shellexperiencehost.exe", "startmenuexperiencehost.exe", "izolate.exe":
				return ""
			}
		}
		if policy.roots[key] {
			if depth == 0 {
				return ""
			}
			return file
		}
		if policy.stops[key] || parent == pid {
			return ""
		}
		if v, ok := policy.instances[pid]; ok && born == v.Started && strings.EqualFold(file, v.File) && policy.roots[strings.ToLower(v.Owner)] {
			fallback = v.Owner
		}
		childTime, pid = born, parent
	}
	return fallback
}
