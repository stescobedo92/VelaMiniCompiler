CREATE TABLE authors (
    id INTEGER PRIMARY KEY,
    name TEXT NOT NULL
) STRICT;

CREATE TABLE books (
    id INTEGER PRIMARY KEY,
    author_id INTEGER NOT NULL REFERENCES authors(id),
    title TEXT NOT NULL CHECK (length(trim(title)) BETWEEN 1 AND 120),
    stock INTEGER NOT NULL DEFAULT 0 CHECK (stock >= 0)
) STRICT;

CREATE INDEX books_by_author ON books(author_id, id);

INSERT INTO authors(id, name) VALUES (1, 'Ada Lovelace'), (2, 'Grace Hopper');
INSERT INTO books(author_id, title, stock) VALUES (1, 'Notes', 3), (2, 'Compilers', 0), (1, 'Letters', 7);
