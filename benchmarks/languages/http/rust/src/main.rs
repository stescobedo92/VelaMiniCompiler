use axum::{extract::Path, routing::get, Json, Router};
use serde::{Deserialize, Serialize};
#[derive(Serialize, Deserialize)]
struct Item { id: i32, name: String, price: f64, tags: Vec<String> }
fn items() -> Vec<Item> {
    (0..10).map(|i| Item { id: i, name: format!("item {i}"), price: 1.5 * i as f64, tags: vec!["a".into(), "b".into()] }).collect()
}
#[tokio::main]
async fn main() {
    let app = Router::new()
        .route("/plain", get(|| async { "Hello, World!" }))
        .route("/items", get(|| async { Json(items()) }).post(|Json(item): Json<Item>| async { Json(item) }))
        .route("/items/{id}", get(|Path(id): Path<String>| async move { id }));
    let listener = tokio::net::TcpListener::bind("127.0.0.1:18090").await.unwrap();
    axum::serve(listener, app).await.unwrap();
}
