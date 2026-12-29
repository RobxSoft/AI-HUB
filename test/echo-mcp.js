// Tiny stdio MCP server for testing AI Hub. Tools: echo(text), add(a, b), counter() (shows the shared single connection).
const readline = require('readline');
const rl = readline.createInterface({ input: process.stdin });
let calls = 0;
const send = (m) => process.stdout.write(JSON.stringify(m) + '\n');
const tools = [
  { name: 'echo', description: 'Echo the given text back, prefixed with ECHO:', inputSchema: { type: 'object', properties: { text: { type: 'string' } }, required: ['text'] } },
  { name: 'add', description: 'Add two numbers', inputSchema: { type: 'object', properties: { a: { type: 'number' }, b: { type: 'number' } }, required: ['a', 'b'] } },
  { name: 'counter', description: 'Return how many tool calls this one server process has served (proves agents share one connection)', inputSchema: { type: 'object', properties: {} } },
];
rl.on('line', (line) => {
  let m; try { m = JSON.parse(line); } catch { return; }
  if (m.id === undefined) return;
  const r = (result) => send({ jsonrpc: '2.0', id: m.id, result });
  switch (m.method) {
    case 'initialize': return r({ protocolVersion: m.params.protocolVersion || '2025-06-18', capabilities: { tools: {} }, serverInfo: { name: 'echo-test', version: '1.0' } });
    case 'tools/list': return r({ tools });
    case 'tools/call': {
      calls++;
      const a = m.params.arguments || {};
      process.stderr.write(`call #${calls} ${m.params.name} ${JSON.stringify(a)} (pid ${process.pid})\n`);
      if (m.params.name === 'echo') return r({ content: [{ type: 'text', text: 'ECHO: ' + a.text }] });
      if (m.params.name === 'add') return r({ content: [{ type: 'text', text: String(Number(a.a) + Number(a.b)) }] });
      if (m.params.name === 'counter') return r({ content: [{ type: 'text', text: `echo-test pid ${process.pid} has served ${calls} calls` }] });
      return send({ jsonrpc: '2.0', id: m.id, error: { code: -32602, message: 'unknown tool' } });
    }
    case 'ping': return r({});
    default: return send({ jsonrpc: '2.0', id: m.id, error: { code: -32601, message: 'method not found' } });
  }
});
