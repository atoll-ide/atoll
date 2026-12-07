# Python: decorators, f-strings, type hints, async
from __future__ import annotations

import asyncio
from dataclasses import dataclass, field


@dataclass
class Task:
    name: str
    priority: int = 0
    tags: list[str] = field(default_factory=list)

    def describe(self) -> str:
        """Docstring: should look like a string."""
        return f"{self.name} (priority {self.priority:>3})"


async def run(tasks: list[Task]) -> int:
    done = 0
    for task in sorted(tasks, key=lambda t: -t.priority):
        await asyncio.sleep(0.01)
        print(task.describe())
        done += 1 if task.priority >= 0x0A else 0
    return done


if __name__ == "__main__":
    result = asyncio.run(run([Task("build", 10), Task("test", 5, ["ci"])]))
    assert result is not None and result >= 0
