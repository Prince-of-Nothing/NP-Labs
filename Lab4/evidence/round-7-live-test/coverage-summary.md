# Round 7: coverage summary

Measured on the Windows PC (Windows 11, Go 1.27.4, .NET SDK 10.0.404), code of round 7.

## Go (all six programs): `go build -cover`, statement coverage

The whole Lab 4 suite (`Lab4/tests/lab4_suite.py`, 354 checks, all passed) was run against
binaries built with `go build -cover`; `GOCOVERDIR` collected the data. The live walkthrough
(`Lab4/tests/live/live.py`, 46 checks) ran the same binaries and its data is merged below.

| Package | Suite run | Live run | Suite + live |
|---|---|---|---|
| HTTP broker | 75.7% | 54.6% | 75.8% |
| HTTP publisher | 82.8% | - | 82.8% |
| HTTP subscriber | 24.5% | 24.5% | 24.5% |
| gRPC broker | 55.8% | 55.7% | 61.9% |
| gRPC publisher | 84.4% | - | 84.4% |
| gRPC subscriber | 34.0% | 34.0% | 34.0% |
| gRPC generated stubs (`pb`) | 43.6% | 39.8% | 43.6% |

Why the subscribers look low: the suite and the live run stop their subscribers with a forced
exit, and Go writes no coverage data for a process that is killed or interrupted that way. The
subscribers' wildcard, login and replay paths do run (the suite's `wildcard` phase and the live
walkthrough check them), so these numbers are a lower bound. The generated protobuf code is
included in the gRPC rows.

## C# (both brokers): Microsoft code coverage, in-process tests

The C# brokers run as separate processes in the suite, which the collector cannot follow. So the
C# numbers come from two xunit tests (`Lab4/tests/coverage-cs/`) that start each broker's
entry point in the test process and drive it over HTTP or gRPC: admin commands, publish and its
refusals, topic creation with `*`, a subscriber account with replay after a close, acknowledgements,
the 401/403 refusals, the 408 for a slow body, and the position and subscriber files.

| Broker | Lines covered | Notes |
|---|---|---|
| HTTP | 860 of 1232 = 69.8% | the whole assembly, including the `admin` code |
| gRPC | 655 of 964 = 67.9% | generated protobuf classes (1130 lines, almost never run) are left out |

Largest hand-written classes, HTTP: `Program` 66%, `AdminCli` 77%, `Positions` 55%, `CredFiles` 76%,
`Ownership` 69%, `Secrets` 86%. gRPC: `BrokerService` 55%, `AdminCli` 79%, `Positions` 48%,
`Subscribe` 74%, `DeliveryLoop` 72%, `Ownership` 69%.

## Limits

- The C# figures are for the in-process tests, not for the suite's separate processes.
- The clients (C# subscribers and publishers) are not in the C# figures.
- Coverage is statement and line coverage, not branch coverage, and it says nothing about
  correctness; the checks in the suite and the live walkthrough do that.

## Files

- `suite-coverage-run.log`: the instrumented suite run (354 of 354).
- `suite-full-run.log`: the first full run of round 7 (353 of 354): its one failure, the C# HTTP broker's Ctrl+Break exit, was fixed afterwards and the robustness phase then passed 42 of 42.
- `live-run.log`, `live-transcript.jsonl`: the live walkthrough (46 of 46 checks, 0 failed; 408 on both HTTP brokers). The video is rendered from the transcript; the video file is not committed.
