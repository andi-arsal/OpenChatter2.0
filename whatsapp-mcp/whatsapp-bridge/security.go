package main

import (
	"crypto/subtle"
	"net"
	"net/http"
	"os"
)

// Bridge bisa mengirim pesan dan membaca berkas, jadi localhost saja tidak cukup: halaman web
// di browser juga bisa memanggil 127.0.0.1. Host diperiksa (DNS rebinding), permintaan dari
// browser (ber-Origin) ditolak, dan bila WA_BRIDGE_TOKEN diisi setiap permintaan wajib membawanya.
func secured(next http.Handler) http.Handler {
	token := os.Getenv("WA_BRIDGE_TOKEN")
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		host, _, err := net.SplitHostPort(r.Host)
		if err != nil {
			host = r.Host
		}
		if host != "127.0.0.1" && host != "localhost" {
			http.Error(w, "Forbidden", http.StatusForbidden)
			return
		}
		if r.Header.Get("Origin") != "" {
			http.Error(w, "Forbidden", http.StatusForbidden)
			return
		}
		if token != "" && subtle.ConstantTimeCompare([]byte(r.Header.Get("Authorization")), []byte("Bearer "+token)) != 1 {
			http.Error(w, "Unauthorized", http.StatusUnauthorized)
			return
		}
		next.ServeHTTP(w, r)
	})
}
