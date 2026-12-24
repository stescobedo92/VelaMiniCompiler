package main

import (
	"encoding/json"
	"fmt"
	"net/http"
)

type Item struct {
	Id    int      `json:"id"`
	Name  string   `json:"name"`
	Price float64  `json:"price"`
	Tags  []string `json:"tags"`
}

func items() []Item {
	list := []Item{}
	for i := 0; i < 10; i++ {
		list = append(list, Item{i, fmt.Sprintf("item %d", i), 1.5 * float64(i), []string{"a", "b"}})
	}
	return list
}

func send(w http.ResponseWriter, v any) {
	b, err := json.Marshal(v)
	if err != nil {
		http.Error(w, "error", 500)
		return
	}
	w.Header().Set("Content-Type", "application/json")
	w.Write(b)
}

func main() {
	http.HandleFunc("GET /plain", func(w http.ResponseWriter, r *http.Request) { w.Write([]byte("Hello, World!")) })
	http.HandleFunc("GET /items", func(w http.ResponseWriter, r *http.Request) { send(w, items()) })
	http.HandleFunc("GET /items/{id}", func(w http.ResponseWriter, r *http.Request) { w.Write([]byte(r.PathValue("id"))) })
	http.HandleFunc("POST /items", func(w http.ResponseWriter, r *http.Request) {
		var item Item
		if json.NewDecoder(r.Body).Decode(&item) != nil {
			http.Error(w, "error", 400)
			return
		}
		send(w, item)
	})
	panic(http.ListenAndServe("127.0.0.1:18090", nil))
}
