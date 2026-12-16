//go:build windows

package shell

import (
	"os"
	"syscall"
	"unsafe"
)

var (
	kernel32 = syscall.NewLazyDLL("kernel32.dll")
	getMode  = kernel32.NewProc("GetConsoleMode")
	setMode  = kernel32.NewProc("SetConsoleMode")
)

const enableEchoInput = 0x0004

// hideEcho turns the echo of the console off and returns the function that turns it back on.
func hideEcho() func() {
	h := os.Stdin.Fd()
	var mode uint32
	if r, _, _ := getMode.Call(h, uintptr(unsafe.Pointer(&mode))); r == 0 {
		return func() {}
	}
	setMode.Call(h, uintptr(mode&^enableEchoInput))
	return func() { setMode.Call(h, uintptr(mode)) }
}
