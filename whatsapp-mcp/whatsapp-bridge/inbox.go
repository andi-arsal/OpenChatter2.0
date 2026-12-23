package main

import (
	"context"
	"encoding/json"
	"net/http"
	"strconv"
	"sync"
	"time"

	"go.mau.fi/whatsmeow"
	"go.mau.fi/whatsmeow/types"
	"go.mau.fi/whatsmeow/types/events"
)

// Antrean pesan obrolan pribadi yang baru masuk, untuk asisten balas otomatis. Hanya disimpan di
// memori; riwayat (history sync), grup, status, dan newsletter tidak dimasukkan.
type inboxItem struct {
	Seq       int64  `json:"seq"`
	ID        string `json:"id"`
	Chat      string `json:"chat"`
	Number    string `json:"number"`
	Name      string `json:"name"`
	Text      string `json:"text"`
	Media     string `json:"media"`
	FromMe    bool   `json:"from_me"`
	Timestamp int64  `json:"timestamp"`
}

const inboxLimit = 500

var (
	inboxMu    sync.Mutex
	inbox      []inboxItem
	inboxSeq   int64
	inboxEpoch = strconv.FormatInt(time.Now().UnixNano(), 36)
)

func addToInbox(client *whatsmeow.Client, msg *events.Message) {
	chat := msg.Info.Chat
	if msg.Info.IsGroup || (chat.Server != types.DefaultUserServer && chat.Server != types.HiddenUserServer) {
		return
	}
	text := extractTextContent(msg.Message)
	media, _, _, _, _, _, _ := extractMediaInfo(msg.Message)
	if text == "" && media == "" {
		return
	}

	// Obrolan bisa memakai alamat @lid; nomor telepon dicari agar daftar nomor tetap berlaku.
	number := chat.User
	if chat.Server == types.HiddenUserServer {
		number = ""
		if pn, err := client.Store.LIDs.GetPNForLID(context.Background(), chat); err == nil && !pn.IsEmpty() {
			number = pn.User
		}
	}
	// Catatan ke diri sendiri bukan percakapan dengan orang lain.
	if own := client.Store.ID; own != nil && (number == own.User || chat.User == own.User || chat.User == client.Store.LID.User) {
		return
	}

	inboxMu.Lock()
	defer inboxMu.Unlock()
	inboxSeq++
	inbox = append(inbox, inboxItem{
		Seq: inboxSeq, ID: msg.Info.ID, Chat: chat.ToNonAD().String(), Number: number,
		Name: msg.Info.PushName, Text: text, Media: media,
		FromMe: msg.Info.IsFromMe, Timestamp: msg.Info.Timestamp.Unix(),
	})
	if len(inbox) > inboxLimit {
		inbox = inbox[len(inbox)-inboxLimit:]
	}
}

func handleInbox(w http.ResponseWriter, r *http.Request) {
	after, _ := strconv.ParseInt(r.URL.Query().Get("after"), 10, 64)
	items := []inboxItem{}
	inboxMu.Lock()
	for _, item := range inbox {
		if item.Seq > after {
			items = append(items, item)
		}
	}
	last := inboxSeq
	inboxMu.Unlock()
	w.Header().Set("Content-Type", "application/json")
	json.NewEncoder(w).Encode(map[string]interface{}{"epoch": inboxEpoch, "last": last, "items": items})
}
