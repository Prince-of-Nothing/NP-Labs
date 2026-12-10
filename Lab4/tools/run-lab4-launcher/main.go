// run-lab4.exe: a small launcher for run-lab4.ps1.
//
// The exe used to hold a compiled copy of the script, so it could fall behind the
// script. This launcher holds no copy: it starts run-lab4.ps1 from the folder where
// the exe is, with the same arguments, so the exe and the script always do the same.
//
// Build for Windows (from this folder):
//
//	GOOS=windows GOARCH=amd64 CGO_ENABLED=0 go build -ldflags "-s -w" -o run-lab4.exe .
//
// and put run-lab4.exe next to run-lab4.ps1 (the repository root).
package main

import (
	"fmt"
	"os"
	"os/exec"
	"os/signal"
	"path/filepath"
)

func main() {
	exe, err := os.Executable()
	if err != nil {
		fmt.Fprintln(os.Stderr, "run-lab4: cannot find itself:", err)
		os.Exit(1)
	}
	script := filepath.Join(filepath.Dir(exe), "run-lab4.ps1")
	if _, err := os.Stat(script); err != nil {
		fmt.Fprintf(os.Stderr, "run-lab4: %s not found. Keep run-lab4.exe in the same folder as run-lab4.ps1.\n", script)
		os.Exit(1)
	}

	// Windows PowerShell is on every Windows PC. PowerShell 7 (pwsh) is the fallback.
	shell := ""
	for _, name := range []string{"powershell.exe", "pwsh.exe", "pwsh"} {
		if p, err := exec.LookPath(name); err == nil {
			shell = p
			break
		}
	}
	if shell == "" {
		fmt.Fprintln(os.Stderr, "run-lab4: PowerShell was not found on this computer.")
		os.Exit(1)
	}

	args := append([]string{"-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script}, os.Args[1:]...)
	cmd := exec.Command(shell, args...)
	cmd.Stdin, cmd.Stdout, cmd.Stderr = os.Stdin, os.Stdout, os.Stderr

	// Ctrl+C reaches the script too (same console). The launcher stays alive until the
	// script has finished, then returns its exit code.
	signal.Ignore(os.Interrupt)

	if err := cmd.Run(); err != nil {
		if ee, ok := err.(*exec.ExitError); ok {
			os.Exit(ee.ExitCode())
		}
		fmt.Fprintln(os.Stderr, "run-lab4:", err)
		os.Exit(1)
	}
}
