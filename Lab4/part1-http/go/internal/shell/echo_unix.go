//go:build !windows

package shell

import (
	"os"
	"os/exec"
)

// hideEcho turns the echo of the terminal off (with stty, which every Linux, macOS and Termux
// system has) and returns the function that turns it back on.
func hideEcho() func() {
	off := exec.Command("stty", "-echo")
	off.Stdin = os.Stdin
	if off.Run() != nil {
		return func() {}
	}
	return func() {
		on := exec.Command("stty", "echo")
		on.Stdin = os.Stdin
		on.Run()
	}
}
