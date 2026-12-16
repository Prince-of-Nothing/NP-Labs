# Lab 4: manual test with the three commands

A short manual check of both protocols, on one computer. A phone is optional. The commands and their options
are in [RUN-LAB4.md](RUN-LAB4.md).

Open three windows in the repository root. On Windows use `.\run-lab4.cmd`, elsewhere `./run-lab4.sh`.

## 1. HTTP

| Window | Command | Then type |
|---|---|---|
| 1 | `broker` | nothing; leave it running |
| 2 | `subscriber` | `/register "bob" "bobpass"`, then `/subscribe "grades"` |
| 3 | `publisher` | `/register "ana" "anapass"`, `/create_topic "grades" "topicpw"`, `/publish "grades" "hello"` |

Window 2 prints `grades #<id> ana: hello` within about a second.

Still in window 3 (`/exit` leaves a prompt or focus mode):

- `/publish_focus "grades"`, type two lines, `/exit`. Both lines reach window 2.
- In window 2, Ctrl+C. In window 3, publish two messages. Start the subscriber again, and in it type
  `/login "bob" "bobpass"`. The two messages are printed first.
- In window 2, `/unsubscribe "grades"`. Publish once more in window 3: window 2 prints nothing.

## 2. Restart

Stop the broker (Ctrl+C in window 1) and start it again. Publish in window 3 without authenticating again: the
publisher logs in by itself and the topic is still its own. A subscriber that is still running logs in by itself too,
and keeps receiving.

## 3. gRPC

Repeat section 1 with `broker -p grpc` in window 1. The gRPC broker listens on port 5000. The clients find the
broker that is running, so the commands of sections 1 and 2 stay the same. A client that finds no broker still
starts: type `/port 5000` at its prompt first. Both brokers can also run at once on
the same folder: then an account made through one works on the other, and a message published through one is
delivered to the subscribers of the other (the default folder `~/lab4-data` is shared).

## 4. Another device (optional)

Start the broker with `broker -a 0.0.0.0:8080` (gRPC: `broker -p grpc`, which listens on every address on port
5000). On the other device, run `publisher -b <address printed by the broker>:8080` (gRPC: `publisher -b
<address>:5000`). On Windows, see "Other devices" in RUN-LAB4.md.
