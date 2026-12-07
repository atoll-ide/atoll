// TypeScript: interfaces, generics, decorators-like syntax, template strings
import { readFile } from "fs/promises";

export interface User {
  id: number;
  name: string;
  tags?: string[];
}

type Result<T> = { ok: true; value: T } | { ok: false; error: Error };

export class UserService<T extends User> {
  private readonly cache = new Map<number, T>();

  constructor(private readonly baseUrl: string = "https://example.com") {}

  async load(id: number): Promise<Result<T>> {
    const cached = this.cache.get(id);
    if (cached) return { ok: true, value: cached };
    try {
      const raw = await readFile(`${this.baseUrl}/users/${id}.json`, "utf-8");
      const user = JSON.parse(raw) as T;
      this.cache.set(id, user);
      return { ok: true, value: user };
    } catch (e) {
      return { ok: false, error: e as Error };
    }
  }
}

const enum Level { Low = 1, High = 0xff }
const ratio = 3.14 * 2e3 / Level.High;
