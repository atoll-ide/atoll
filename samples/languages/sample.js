// JavaScript: classes, arrow functions, regex, template strings
"use strict";

const API = "https://example.com/api";
const pattern = /^[a-z0-9._-]+@[a-z]+\.[a-z]{2,}$/i;

class Store {
  #items = [];

  add(item) {
    if (!pattern.test(item.email)) throw new TypeError(`Bad email: ${item.email}`);
    this.#items.push({ ...item, createdAt: Date.now() });
    return this;
  }

  get size() { return this.#items.length; }
}

export const store = new Store();
export const total = [1, 2.5, 0x10, 1e3].reduce((a, b) => a + b, 0);
