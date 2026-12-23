CREATE TABLE products (
    code TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    units INTEGER NOT NULL CHECK (units >= 0)
);
INSERT INTO products(code, name, units) VALUES ('coffee', 'Coffee, 1 kg', 20), ('tea', 'Green tea', 3);
