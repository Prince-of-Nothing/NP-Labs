package lab

import (
	"context"
	"encoding/json"
	"fmt"
	"net/http"
	"strconv"
	"strings"
	"time"

	pb "nplabs/lab4grpc/pb"
)

// DefaultBrokers are the addresses the clients try when none is given: the HTTP broker's default port, then
// the gRPC broker's.
var DefaultBrokers = []string{"localhost:8080", "localhost:5000"}

// probeTimeout is how long one probe waits. A broker that is not running refuses at once; this bounds a
// port that accepts the connection and then says nothing.
const probeTimeout = time.Second

// Connect finds the broker to use among the addresses, in order. An address is host:port (HTTP is tried, then
// gRPC), http://host:port (HTTP only) or grpc://host:port (gRPC only). The first address that answers is used.
// It returns the backend and what was found, for example "HTTP at http://localhost:8080".
func Connect(addresses []string) (Backend, string, error) {
	for _, address := range addresses {
		address = strings.TrimSuffix(address, "/")
		switch {
		case strings.HasPrefix(address, "http://") || strings.HasPrefix(address, "https://"):
			if probeHTTP(address) {
				return NewHTTP(address), "HTTP at " + address, nil
			}
		case strings.HasPrefix(address, "grpc://"):
			if g, ok := probeGRPC(address); ok {
				return g, "gRPC at " + strings.TrimPrefix(address, "grpc://"), nil
			}
		default:
			if probeHTTP("http://" + address) {
				return NewHTTP("http://" + address), "HTTP at http://" + address, nil
			}
			if g, ok := probeGRPC(address); ok {
				return g, "gRPC at " + address, nil
			}
		}
	}
	return nil, "", fmt.Errorf("no broker answers at %s", strings.Join(addresses, ", "))
}

// ValidPort reports whether text is a port number from 1 to 65535.
func ValidPort(text string) bool {
	port, err := strconv.Atoi(text)
	return err == nil && port >= 1 && port <= 65535
}

// probeHTTP reports whether an HTTP broker answers GET /topics with a JSON list.
func probeHTTP(base string) bool {
	client := &http.Client{Timeout: probeTimeout}
	resp, err := client.Get(strings.TrimSuffix(base, "/") + "/topics")
	if err != nil {
		return false
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		return false
	}
	var list []json.RawMessage
	return json.NewDecoder(resp.Body).Decode(&list) == nil
}

// probeGRPC reports whether a gRPC broker answers ListTopics, and returns the client when it does.
func probeGRPC(address string) (*GRPC, bool) {
	g, err := NewGRPC(address)
	if err != nil {
		return nil, false
	}
	ctx, cancel := context.WithTimeout(context.Background(), probeTimeout)
	defer cancel()
	if _, err := g.client.ListTopics(ctx, &pb.ListTopicsRequest{}); err != nil {
		return nil, false
	}
	return g, true
}
