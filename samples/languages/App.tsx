// React + TSX: JSX tags, attributes, hooks
import React, { useState } from "react";

interface Props {
  title: string;
  initial?: number;
}

export default function App({ title, initial = 0 }: Props) {
  const [count, setCount] = useState<number>(initial);

  return (
    <main className="app" data-count={count}>
      <h1>{title}</h1>
      <button onClick={() => setCount(count + 1)} disabled={count >= 10}>
        Clicked {count} times
      </button>
    </main>
  );
}
