# 🤖 LM Local

**LM Local** is an AI coding assistant for Visual Studio 2022/2026 with agentic capabilities. It works with local engines (LM Studio, Ollama, Jan, Llama.cpp, Unsloth) and cloud providers (Anthropic, OpenAI and OpenAI-compatible APIs). You can ask it to edit code, run builds/tests, and apply changes in a multi-turn conversational flow, with specialized subagents extending its capabilities for complex tasks.


![Visual Studio](https://img.shields.io/badge/Visual%20Studio-2022%20%2F%202026-purple?style=flat&logo=visual-studio)
![License](https://img.shields.io/badge/License-MIT-green)


> **Safe & Controlled:** By default, all AI tools are **disabled** – the AI cannot browse or change your files on its own. You choose whether it may read files, or also change them. Edits made by the built‑in file tools are tracked in the Changes panel with one‑click rollback; changes made by [commands](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--run-command) are not. The codebase is open‑source – inspect it or contribute on [GitHub](https://github.com/truehot/LMLocal).
>
> **Privacy:** With a local model on your computer, your code stays there. With a cloud provider, your prompts and the code the AI reads are sent to that provider: check its privacy policy before you use it with private code.


## 📸 Screenshots

<a href="https://raw.githubusercontent.com/truehot/LMLocal/main/Assets/2022_dark_mid.png" target="_blank">
  <img src="https://raw.githubusercontent.com/truehot/LMLocal/main/Assets/2022_dark_mid.png" alt="VS 2022 - mid dark" width="10%" />
</a>

<a href="https://raw.githubusercontent.com/truehot/LMLocal/main/Assets/2022_mid_light.png" target="_blank">
  <img src="https://raw.githubusercontent.com/truehot/LMLocal/main/Assets/2022_mid_light.png" alt="VS 2022 - mid light" width="10%" />
</a>



## 📖 Table of Contents

- [Core Features](#content--core-features)
- [Requirements](#content--requirements)
- [Installation](#content--installation)
- [Getting Started](#content--getting-started)
- [All Features](#content--all-features)
- [Troubleshooting](#content--troubleshooting)
- [Data & Configuration](#content--data--configuration)
- [License & Compliance & Third-Party](#content--license--compliance--third-party)

**In the [Guide](https://github.com/truehot/LMLocal/blob/main/GUIDE.md):**

- <a id="content--providers"></a>[Providers](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--providers)
- <a id="content--models-dialog"></a>[Models](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--models-dialog)
- <a id="content--builtin-ai-tools"></a>[Built‑in AI Tools](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--builtin-ai-tools)
- <a id="content--list-of-builtin-tools"></a>[List of built‑in tools](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--list-of-builtin-tools)
- <a id="content--csharp-scripts"></a>[C# Scripts](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--csharp-scripts)
- <a id="content--run-command"></a>[Running Commands](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--run-command)
- <a id="content--subagents"></a>[Sub Agents](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--subagents)
- <a id="content--ai-instructions--modes"></a>[AI Instructions & Modes](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--ai-instructions--modes)
- <a id="content--chat-history-dialog"></a>[Chat History Dialog](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--chat-history-dialog)
- <a id="content--image-attachments-multimodal-chat"></a>[Image Attachments (Multimodal Chat)](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--image-attachments-multimodal-chat)
- <a id="content--smart-workflows--best-practices"></a>[Smart Workflows & Best Practices](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--smart-workflows--best-practices)
- <a id="content--auto-completions"></a>[Auto-Completions](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--auto-completions)
- <a id="content--context-menu-commands"></a>[Context Menu Commands](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--context-menu-commands)
- <a id="content--explain-debugger-stops"></a>[Explain Debugger Stops](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--explain-debugger-stops)
- <a id="content--model-context-protocol-mcp-support"></a>[Model Context Protocol (MCP) Support](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--model-context-protocol-mcp-support)
- <a id="content--how-to-configure-mcp-servers"></a>[How to Configure MCP Servers](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--how-to-configure-mcp-servers)


<a id="content--core-features"></a>
## ⚡ Core Features

- **💬 Chat & Agentic Actions** – In‑IDE chat that can edit files, build and run tests; file edits are shown in the Changes panel with one‑click rollback. Tools are off by default.
- **🌐 Local & Cloud LLMs** – Works with LM Studio, Ollama, Jan, Llama.cpp, Unsloth and cloud providers (Anthropic, OpenAI or any OpenAI‑compatible API).
- **🤖 Subagents** – Specialised [subagents](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--subagents) for code search, builds/tests, history lookup, architecture and review, each with its own model; the main model gets compact results and uses fewer tokens.
- **📜 C# Scripts** – The AI writes and runs short [C# scripts](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--csharp-scripts) in an isolated process to count, group and measure things in your solution or folder. Off by default.
- **▶️ Run Commands** – The AI can run `dotnet`, `npm` and `npx` [commands](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--run-command) with your approval. Their changes cannot be rolled back in the Changes panel. Off by default.
- **📁 Solution or Folder** – Works with an open solution and in Open Folder mode (**File > Open > Folder**).
- **🐞 Explain Errors & Debugger Stops** – Explain selected Error List entries or the current breakpoint/exception in one click.
- **⌨️ Inline Autocompletions** – Multiline ghost-text suggestions at the end of a line from a local FIM model.
- **📂 Workspace Context** – Attach the active file with `+`, or send a selection, files or open tabs from the context menus.
- **🔌 MCP Extensibility** – Add external tools via Model Context Protocol (stdio/http).



<a id="content--requirements"></a>
## 🛠 Requirements

To use LM Local, you need:
- **Visual Studio 2022 (17.8 or later) or 2026**
- Microsoft Edge WebView2 (included in Windows 10/11 by default; corporate users should ensure it is not disabled via Group Policy)
- **An AI Backend / Provider** (choose one):
  * **Cloud Providers:** Anthropic, OpenAI or any OpenAI-compatible API (DeepSeek, Groq, OpenRouter, Google AI Studio, etc. — requires an API key).
  * **Local Engines** (must be installed and running with a loaded model):
    * **LM Studio** (local server at `http://localhost:1234`)
    * **Ollama** (local server at `http://localhost:11434`)
    * **Jan** (local server at `http://localhost:1337`)
    * **Llama.cpp** (local server at `http://localhost:9931`)
    * **Unsloth** (local server at `http://localhost:8888`)



<a id="content--installation"></a>
## 🚀 Installation

### Option 1: Visual Studio Marketplace (Recommended)
1. Open Visual Studio.
2. Go to `Extensions` > `Manage Extensions`.
3. Search for **LM Local** and click **Download**.
4. Restart Visual Studio to complete the installation.

### Option 2: Manual VSIX
1. Download the `.vsix` file from the [Marketplace](https://marketplace.visualstudio.com/items?itemName=7gsocvrdqco5wtvsp3nuym3pxrwnwxxr7yuow4ymkl5of6epygaa.LMLocal).
2. Double-click the file and follow the VSIX Installer prompts.



<a id="content--getting-started"></a>
## 🏁 Getting Started

### Part 1. Initial Setup (One-Time Configuration)

1. **Launch:** Open the **LM Local** tool window using one of the following methods:
   * **Method A:** In the top menu, go to **Tools ➔ LM Local**.
   * **Method B:** In the top menu, go to **View ➔ Other Windows ➔ LM Local**.
2. **Position the Window (Optional):** Click and drag the opened window to dock it wherever fits your workflow best — for example, right next to the **Solution Explorer**.
3. **Configure Your Provider:** 
   * Click the menu icon (**`…`**) and open **Settings...**.
   * In the **AI provider** dropdown, select your preferred backend:
     * **LM Studio (local)** – Automatically targets `http://localhost:1234`
     * **Ollama (local)** – Automatically targets `http://localhost:11434`
     * **Jan (local)** – Automatically targets `http://localhost:1337`
     * **Llama.cpp (local)** – Automatically targets `http://localhost:9931`
     * **Unsloth (local)** – Automatically targets `http://localhost:8888`
     * **OpenAI compatible (custom)** – Allows you to supply a custom base URL and authorization keys for remote endpoints or custom gateways.
   * These types are not in the dropdown until you add a profile with them in **Providers...** (**+ Add Profile** ➔ **Provider type**); then select that profile here:
     * **OpenAI Responses API** – For OpenAI models that use reasoning together with tools. Choose it when **OpenAI compatible** fails with *"Function tools with reasoning_effort are not supported"*. For other OpenAI-style services, keep **OpenAI compatible**.
     * **Anthropic Messages API** – For Claude models directly at `https://api.anthropic.com`, with tools, visible thinking, images and prompt caching.
     * **DeepSeek (cloud)**, **Gemini (cloud)**, **Together AI (cloud)** – The API base URL is filled in automatically; you only add your API key.
   * *Note: Choosing a local provider automatically configures the correct default port and endpoint structure. For local Microsoft Foundry, select `OpenAI compatible` and use `http://127.0.0.1:<port>` (where `<port>` is your active service port).*
   * *Tip: If you have multiple providers, it is recommended to set them up first via the "Providers..." menu option.*
4. **Verify the Connection:**
   * Click the **"Test"** button located directly to the right of the **API Base URL** input field. 
   * This pings the specified endpoint to verify if the server is active, accessible, and correctly responding.
5. **Save and Select a Model:** Click **Save**. If the top header shows **Select model...**, click it and choose a model.


### Part 2. How to Use the Chat

6. **Select an Instruction Preset (Optional):** Open the **AI Instructions...** window from the menu, pick a preset and click **Save**. After that, switch presets from the dropdown in the chat bar.
   * Each preset has its own pre-configured system prompt and temperature.
   * You can toggle individual presets on/off.
7. **Quick Tool Mode Switch (Optional):** Use the dropdown next to the message input to instantly switch between No tools (AI cannot read or write), Read only (AI can read files but not modify them), and Read & Write (full tool access). 
8. **Context (Optional):** Click the **`+`** button to include the entire content of the active document into the conversation.
9. **Chat:** Type your message and click **Send** or hit `Enter` ⌨️.



## 💡 Interface & Interaction Tips

* **Shortcuts in the Editor:** Send code to the chat without leaving the editor:
  * **`Alt + L`** — Send the selection (or the whole file) to LM Local, like the context menu command.
  * **`Alt + K, Alt + L`** — Send all open files to LM Local.
  * **`Alt + K, Alt + A`** — Send the active tab of each editor group to LM Local (with a split editor, one file from each side).
* **Shortcuts in the Chat:** Standard Chromium browser hotkeys work while the chat has focus:
  * **`Ctrl + C`** / **`Ctrl + V`** — Copy text and paste messages (the right-click context menu is disabled).
  * **`Ctrl + F`** — Open the browser-native search bar to find text within the active conversation.
  * **`Ctrl + P`** — Open the print dialog to export or print the current chat log.
  * **`Ctrl + +`** / **`Ctrl + -`** / **`Ctrl + 0`** (or **`Ctrl + Mouse Wheel`**) — Zoom in, zoom out, or reset the chat font scale.
  * Visual Studio shortcuts, such as **`F5`**, **`Ctrl + Shift + B`** or **`Ctrl + \, E`**, work there too. Shortcuts of the text editor, such as `Ctrl + K, Ctrl + D`, work only in the editor.
* **Copying AI Code:** To copy code blocks generated by the model, click the **`Copy`** button located in the top-right corner of the code block.
* **Copying a Message:** Use the **Copy** button on a message to copy its text.
* **Regenerate & Edit:** On the last exchange, **Regenerate** asks for a new answer (with the currently selected model), and **Edit** lets you change your last prompt and send it again. File edits made by the previous answer stay, unless you choose to discard them in Settings → **Changes**.
* **File Links:** Click a file path in the model's answer to open that file in the editor.
* **Model Reasoning:** The model's internal thinking process is neatly hidden inside the collapsible **`Thoughts`** block at the beginning of the response. Click it anytime to expand and view the full logic.
* **Token & Context Tracking:** Hover your mouse over the top connection bar (where the model name is shown). If supported by your provider (like LM Studio), a tooltip will appear showing exactly how many tokens have been consumed out of the maximum available context limit.
* **Model & Provider Selection:** Click the model name in the top header to open the **Select Model** window. Here you can switch between different AI providers, search or filter models, toggle the "Loaded only" view, and quickly change your active LLM.
* ➕ **Active Window Context:** Click the **`+`** button to include the entire content of the file currently open in the active document. 
  * *Auto-turn off:* The button automatically deactivates after the request is sent, as the document becomes part of the active chat history.
  * *UI & Logs:* The attached file content is kept hidden to avoid cluttering the chat UI, but it is tracked and visible in the extension logs.
* **Drag and Drop:** You can drag and drop a text file (e.g., .txt, .md, .csv) directly into the chat window text input – its content will be loaded automatically.
* **Attach Files (Browse file):** Pick one or more text files from disk; their contents are inserted into the chat input code blocks (same rules as drag & drop).
* **Context Menu:** Right‑click in editor window or solution explorer and choose "Send to LM Local" – this adds the selected content to the chat input (see [Context Menu Commands](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--context-menu-commands)).
* ⏹️ **Stop** – Cancel an active generation or a running conversation summary.
* **"Clear chat" button** – Click the clear history icon (located next to the menu button in the top-right corner) to open a confirmation dialog, allowing you to choose how to handle the current conversation context:
  * **Start fresh:** Clear everything and open a completely empty chat.
  * **Exact copy of the last exchange:** Copy your last message along with the AI's answer into the new chat's history.
  * **Consolidate last completed exchange:** Start the new chat with your last prompt, the files read in that step (each once; files edited later are left out) and only the final answer.
  * **Summarize and move context:** Send a quick request to the AI to summarize this conversation, then save it as the first message in the new chat.



<a id="content--all-features"></a>
## ✨ All features

### Interface & User Experience
- ☁️ **In-IDE Chat UI** – Tool window for LLM interaction without switching applications.
- 🌊 **Streaming Responses** – Real-time token delivery for instant visual feedback.
- 🤖 **Model & Provider Hot-Swapping** – Switch between AI models or providers on the fly directly from the chat header, automatically preserving your active session context.
- 🎨 **Visual Themes** – Multi-theme support (Dark, Mid-Dark, Mid-Light, Light).
- 📋 **Quick Copy** – Copy buttons on code blocks and on messages.
- 🔁 **Regenerate & Edit** – Regenerate the last answer or edit and resend your last prompt.
- 🔗 **Clickable File Links** – File paths in answers open the file in the editor.
- ↕️ **Collapse Large Code Blocks** – Limits the height of long code snippets with a scrollbar and an expand option.
- 🎭 **Role-Based Presets (Instructions)** – A window with pre-defined AI presets. You can customize each preset's system prompt and temperature, or toggle them on/off.
- ⌨️ **AI Inline Autocompletions** – Multiline ghost-text suggestions at the end of a line from a local FIM model. See [Auto-Completions](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--auto-completions).
- 📄 **Drag & Drop Files** – Drag source files, logs or configs into the chat input: up to 10 files at once, 200 KB each.
- 🖼️ **Image Attachments** – Paste or drag images into the chat input for vision-capable models. See [Image Attachments](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--image-attachments-multimodal-chat).
- ↕️ **Resizable Panels** – Drag the grip above the input or above the Changes panel to adjust their height.
- 📜 **Chat History Dialog** – Browse and load past conversations from history logs.
- 📊 **Usage & Stats** – Token usage, time and speed for today, recent days or the current session, split by model, by solution or folder and by main chat / subagents.
- 🕒 **Message Time** – Each answer shows when it arrived; hover for the full date.
- 🪜 **Tool Calls View** – Choose how tool calls are shown: as a plain list, in a group that starts open, or in a group that starts closed.
- ✅ **Task Panel** – For multi-step requests the model's plan is shown above the status bar with the state of each step.
- 🛡️ **Protect Running AI Requests** – Asks before closing Visual Studio or signing out of Windows while an AI request is still running. Can be turned off in Settings → **Visual Studio**.

### Context & Solution Awareness
- 🛠️ **Advanced AI Tool Integration** – Allows the AI to analyze your open solution or folder, read file contents, and execute actions like building the solution, formatting documents, or running unit tests.
- 🔁 **Tool Loop Prevention** – Stops the run when the model keeps repeating the same tool call.
- 📝 **Automated Code Editing** – Enabled tools can automatically create, delete, or modify code files directly inside Visual Studio.
- 🛡️ **Changes & Rollback Manager** – Review the diffs of all changed files, accept them or roll them back in one click.
- ➕ **Active Window Context** – Dedicated "+" button to include active editor content in the request.
- 🧠 **Thought/Reasoning Support** – Support for reasoning models; "thoughts" are displayed in expandable blocks.
- 🛡️ **Smart History Buffering** – Automatically removes the oldest messages from the chat UI once the history exceeds 200 entries to prevent rendering lag, without affecting the underlying conversation data.
- 🎯 **Context Menu Integration** – Send the selection or the whole file to the chat from the right-click menu. See [Context Menu Commands](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--context-menu-commands).
- 🐞 **Explain Debugger Stops** – Optional: explains a breakpoint or an exception in one click. See [Explain Debugger Stops](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--explain-debugger-stops).
- 📜 **Project Instructions** – Adds your project's instruction file to the system prompt. See [Project Instructions](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#project-instructions).
- 🔄 **Quick Tool Mode Toggle** – Dropdown next to the input box to switch between No tools, Read only, and Read & Write without opening Settings.

### Efficiency & Token Management
- 📉 **Conversation Summarization** – Shortens a long conversation automatically, so it keeps fitting the model's context window.
- 📊 **Live Stats** – Status bar metrics during streaming: approximate speed (tokens/sec) and an approximate running token count. Both values are approximate.
- 🏷️ **Token Stats Badge** – Shows the tokens and the average speed after each response, when the provider reports them.

### Infrastructure & Settings
- ⚙️ **Persistent Settings** – Centralized configuration for API URLs, stream timeouts, and history management.
- 🔌 **Connect on Startup** – Automatically connects to the LLM server on extension startup.
- 🔄 **Auto-Load History on Startup** – Restores the most recent conversation of the open solution or folder.
- 📌 **Keep the Chat Between Solutions** – Optional: the current conversation continues when you open another solution or folder.
- ⏳ **Customizable Timeout** – Adjustable streaming inactivity limit for slower local models (0 = never timeout).
- 🔔 **Flash Taskbar When Done** – Flashes the Visual Studio taskbar icon when a response is ready while Visual Studio is in the background.
- 🚦 **Retry once on rate limit** – Optional setting: when the provider reports too many requests, LM Local waits and sends the request once more.
- 📂 **Local Chat Logging** – Saves your conversations on your computer, separately for each solution or folder.
- 🌐 **Streamable MCP Support** – Adds external tools through local (`stdio`) and remote (`http`) MCP servers.
- 🔒 **Trusted server certificate** – Support for self‑signed/private‑CA certificates via a configurable path to the public certificate.
- 🏷️ **Custom provider headers** – A provider profile can send extra HTTP headers with every request.


<a id="content--troubleshooting"></a>
## 🔧 Troubleshooting

| Issue | Solution |
| :--- | :--- |
| **No model shown** | Ensure a model is fully loaded in the LM Studio "Server" tab. |
| **Connection Error** | Check if the LM Studio Server is **ON** at `http://localhost:1234`. Click **`↻`** to retry. |
| **UI Lag** | Restart the tool window or check your local machine resources (CPU/GPU). |
| **MCP server not detected** | Verify that MCP is enabled in **MCP Extensions…** dialog, check your JSON configuration syntax, and ensure the server process or URL is accessible. |
| **Autocompletions not showing** | Make sure autocompletions are enabled in **Autocompletions…** dialog, and that you have selected a model that supports Fill‑in‑the‑Middle (FIM) – see the list of verified models in the [Auto‑Completions](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--auto-completions) section. Suggestions appear only at the end of a line, and not while the IntelliSense list or an IntelliCode/Copilot suggestion is already shown. |
| **Built‑in tools not being invoked** | Check that **Enable built‑in AI tools (read‑only)** is ticked in Settings → **Tools & Context** (and **Enable built‑in AI tools (write/modify)** too, for tools that change files). Also verify that the specific tool is not disabled in the **Built‑in Tools…** dialog. |
| **Explain banner does not appear on a stop** | Tick **Explain debugger stops** in Settings → **Visual Studio** and keep the LM Local window open while debugging (debug mode has its own window layout, so dock the window once while debugging). The banner appears only in Break Mode on a breakpoint or an exception, not on steps (F10/F11). |
| **Response blocked by content filter** | Rephrase the request. |
| **Response truncated - token limit reached** | Turn on **Summarize long conversations** in Settings → **Chat**, so the chat can shorten its history when the context window is full. If the provider does not report the context length, set it for the model in **Models**. You can also increase Context Length in LM Studio or split the task into smaller parts. |
| **`image_url` variant error** ("unknown variant `image_url`, expected `text`") | The loaded model does **not** support vision/multimodal inputs – it only accepts `text` messages. **Do not include image attachments in your request**. If you need image understanding, switch to a multimodal model (e.g., LLaVA, Qwen-VL, or any model with vision capabilities). |


<a id="content--data--configuration"></a>
## 💾 Data & Configuration

LM Local keeps things simple and stores your preferences locally. Configuration files are maintained in:

`%LOCALAPPDATA%\LMLocalChat\`

The following configuration files are stored there:

| File | Purpose |
| :--- | :--- |
| `settings.json` | Main extension settings (provider, model, UI, timeouts, history). |
| `providers.json` | Saved provider profiles (see [Providers](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--providers)). |
| `models.config.json` | Model records & overrides (see [Models Dialog](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--models-dialog)). |
| `recent-models.json` | Recently used models. |
| `instructions.json` | AI Instructions presets (see [AI Instructions & Modes](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--ai-instructions--modes)). |
| `tools.json` | Enabled/disabled state of built-in tools (Built‑in Tools… dialog). |
| `autocompletions.json` | Auto-completion settings (see [Auto-Completions](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--auto-completions)). |
| `subagents.json` | Subagent (worker agent) definitions and pipelines (`agents[]`, `pipelines[]`). |
| `mcp.json` | MCP server configuration. |
| `scripts.json` | C# script settings, including the model scripts can call (see [C# Scripts](https://github.com/truehot/LMLocal/blob/main/GUIDE.md#content--csharp-scripts)). |
| `ChatHistory\` | Chat session logs (history dialog, session restore). |
| `SubAgentsLogs\` | Sub Agent session logs. |
| `ScriptLlmLogs\` | Logs of the model calls made by C# scripts. |
| `Usage\` | Token usage records for the Usage & Stats dialog. |
| `Approvals\` | Journals of the decisions taken for MCP tool calls, C# script runs and commands. |
| `Snapshots\` | Internal backups used by the Changes panel to revert edits. |
| `WebViewData\` | WebView2 browser data of the chat window. |


If a configuration file cannot be read because of a typo, the next save keeps a copy of it as `<name>.broken`.

### API key storage

API keys are stored as plain text by default. To encrypt them for your Windows account, open **Settings → API Keys** and choose **Windows DPAPI**.

- Before moving the settings to another computer or Windows account, switch back to **Plain text**. Otherwise the keys have to be entered again.
- Do the same before installing an older version of the extension.
- Provider headers, `mcp.json`, chat history, logs and old copies of the files are not encrypted.

<a id="content--license--compliance--third-party"></a>
## 📜 License & Compliance & Third-Party

- **License:** MIT License. See [LICENSE.txt](https://github.com/truehot/LMLocal/blob/main/LICENSE.txt) for details.
- **Compliance:** See [COMPLIANCE.md](https://github.com/truehot/LMLocal/blob/main/COMPLIANCE.md) for EU AI Act and data handling information.
- **Components:**
  - `marked` v15.0.12 (MIT)
  - `highlight.js` v11.9.0 (BSD-3-Clause) 
  - `Acornima` v1.7.0 (BSD-3-Clause) 
  - `AngleSharp` v1.9.0 (MIT)
  - `AngleSharp.Css` v1.3.2 (MIT)
  - `YamlDotNet` v18.1.2 (MIT)
