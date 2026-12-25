# AI Agents

Coding agents inside the IDE: a chat on the right that knows your project, and the official Claude Code in a terminal tab.

## What it does

- **Codex in the chat** with your ChatGPT subscription: answers as they are written, the commands the agent runs with their output, its questions as buttons.
- **Changes under your control:** after each turn you see every changed file, open the difference, keep it or undo it.
- **Context:** the open file goes along with a message, unsaved edits too; other files are attached or dragged from Explorer.
- **Past conversations** of the folder: open one and go on.
- **MCP servers:** your own list and the project's `.mcp.json` or `.vscode/mcp.json`. A server from the project waits for your approval.
- **Other agents** of the ACP registry: Gemini CLI, GitHub Copilot, Grok, Qwen Code, OpenCode, goose and more. OpenCode, Cline and Qwen Code also work with OpenRouter and local models.
- **Claude Code** in a terminal tab with your Claude subscription: a new conversation, the last one, or one you choose.

## Getting started

1. Open a project folder and trust it: agents run commands in it.
2. Open the Agents panel, choose the agent and agree to the download.
3. Sign in. For Codex the browser opens; the IDE never sees the password.

## What is downloaded

- The adapter of the chosen agent and Node.js, into the IDE's folder. A Codex that is already on the computer, for example from VS Code, is used.
- Claude Code is installed by Anthropic's own installer in a terminal tab.

## Good to know

- Claude in the chat works only with an API key; a Claude subscription works in the terminal tab.
- Full access lets an agent read and change any file without asking. Turn it on only for projects you trust.
