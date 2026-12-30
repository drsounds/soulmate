// JSON-RPC 2.0 with Content-Length headers on the standard input and output.
const encoder = new TextEncoder();
const decoder = new TextDecoder();
const pending = new Map();
let lastId = 0;
let handler = () => null;
const output = Deno.stdout;

function send(message) {
  const body = encoder.encode(JSON.stringify(message));
  const header = encoder.encode(`Content-Length: ${body.length}\r\n\r\n`);
  const bytes = new Uint8Array(header.length + body.length);
  bytes.set(header);
  bytes.set(body, header.length);
  for (let written = 0; written < bytes.length;) written += output.writeSync(bytes.subarray(written));
}

export function notify(method, params) { send({ jsonrpc: "2.0", method, params }); }

export function request(method, params) {
  const id = ++lastId;
  return new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject });
    send({ jsonrpc: "2.0", id, method, params });
  });
}

export function onMessage(callback) { handler = callback; }

function receive(message) {
  if (message.method !== undefined) {
    const answer = (result) => message.id !== undefined && send({ jsonrpc: "2.0", id: message.id, result: result ?? null });
    const fail = (error) => message.id !== undefined
      ? send({ jsonrpc: "2.0", id: message.id, error: { code: -32603, message: String(error?.message ?? error) } })
      : notify("log", { level: "error", message: String(error?.stack ?? error) });
    // The handler starts at once, so that documents change in the order of the messages.
    try { Promise.resolve(handler(message.method, message.params ?? {}, message.id)).then(answer, fail); } catch (error) { fail(error); }
  } else if (pending.has(message.id)) {
    const { resolve, reject } = pending.get(message.id);
    pending.delete(message.id);
    if (message.error) reject(new Error(message.error.message)); else resolve(message.result);
  }
}

/** Reads until the application closes the input. */
export async function listen() {
  let buffer = new Uint8Array(0);
  for await (const chunk of Deno.stdin.readable) {
    const joined = new Uint8Array(buffer.length + chunk.length);
    joined.set(buffer);
    joined.set(chunk, buffer.length);
    buffer = joined;
    while (true) {
      let end = -1;
      for (let i = 0; i + 3 < buffer.length; i++) {
        if (buffer[i] === 13 && buffer[i + 1] === 10 && buffer[i + 2] === 13 && buffer[i + 3] === 10) { end = i; break; }
      }
      if (end < 0) break;
      const length = Number(/Content-Length:\s*(\d+)/i.exec(decoder.decode(buffer.subarray(0, end)))?.[1] ?? 0);
      if (buffer.length < end + 4 + length) break;
      const text = decoder.decode(buffer.subarray(end + 4, end + 4 + length));
      buffer = buffer.slice(end + 4 + length);
      receive(JSON.parse(text));
    }
  }
}
