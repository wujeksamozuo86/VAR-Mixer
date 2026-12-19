/* VAR Mixer native Stream Deck plugin.
   Stream Deck passes its websocket port as the first argument. Node 22+ has a
   built-in WebSocket client, so this plugin has no external dependencies. */
const port = process.argv[2];
const pluginUUID = "com.varmixer.streamdeck";
const actions = {
  "com.varmixer.mute": ["mute", "MUTE"],
  "com.varmixer.record": ["record", "REC"],
  "com.varmixer.diagnostics": ["diagnostics", "INFO"]
  ,"com.varmixer.a1up": ["bus/A1/up", "A1 +"]
  ,"com.varmixer.a1down": ["bus/A1/down", "A1 -"]
  ,"com.varmixer.channel1mute": ["channel/0/mute", "CH1 M"]
};

if (!port) process.exit(2);
const socket = new WebSocket(`ws://127.0.0.1:${port}`);
socket.addEventListener("open", () => socket.send(JSON.stringify({ event: "registerPlugin", uuid: pluginUUID })));
socket.addEventListener("message", async (message) => {
  let data;
  try { data = JSON.parse(message.data); } catch { return; }
  if (data.event === "keyDown" && actions[data.action]) {
    const [command] = actions[data.action];
    try { await fetch(`http://127.0.0.1:39123/${command}`); } catch { /* VAR Mixer may not be running. */ }
  }
  if (data.event === "willAppear" && actions[data.action]) {
    const [, title] = actions[data.action];
    socket.send(JSON.stringify({ event: "setTitle", context: data.context, payload: { title, target: 0 } }));
  }
});
socket.addEventListener("error", () => process.exit(1));
