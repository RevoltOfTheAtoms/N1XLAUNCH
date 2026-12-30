# Ports and LAN sharing

## Change a port

**Change port** in a card's **...** menu sets the port a tool starts on. If a port is already taken, the launcher offers
the next free one. That way tools that share a port can run together, such as vLLM and SillyTavern, which both use 8000.

Programs that connect to the tool need the new port as well.

| Tool | How its port changes |
|---|---|
| ComfyUI, launch scripts, SillyTavern, Unsloth | The launcher passes the port when it starts them. Started another way, they use their normal port and the launcher does not see them. |
| vLLM | Changes the `port:` line in all vLLM Monitor profiles |
| Tools you add yourself | Put `{port}` in their start options |
| Ollama, Paperclip | They keep their own port |

## Share a tool on the LAN

**Many of these tools have no password. Sharing one lets everyone on the network use it.**

Use the switch on the card. A running tool has to restart before the change applies.

| Tool | What the switch changes |
|---|---|
| ComfyUI, launch scripts | Runs a copy of the script with only the network address replaced, when it needs another one. The original is not edited. |
| SillyTavern, Unsloth and similar | Adds the tool's own network option when starting it |
| Ollama | Ollama's own "expose to the network" setting |
| vLLM | The `host:` line in the vLLM Monitor profiles |

If the Windows variable `OLLAMA_HOST` is set to something other than this PC, Ollama follows that and its card has no
switch.

## Where the status comes from

The launcher looks at the open network ports. It also shows tools that you started outside it, and a card says so when
its tool opens itself to the network.
