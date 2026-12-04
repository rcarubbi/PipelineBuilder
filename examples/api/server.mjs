import { createServer } from 'node:http';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const orders = {
  orders: [
    { order_id: 2001, territory_code: 'N', status: 'open', amount: 625.50 },
    { order_id: 2002, territory_code: 'S', status: 'open', amount: 310.00 },
    { order_id: 2003, territory_code: 'N', status: 'closed', amount: 90.00 },
    { order_id: 2004, territory_code: 'W', status: 'open', amount: 1420.25 },
    { order_id: 2005, territory_code: 'S', status: 'open', amount: 715.00 },
    { order_id: 2006, territory_code: 'W', status: 'closed', amount: 215.00 },
  ],
};

export function createSampleApiServer() {
  const customers = new Map();
  return createServer(async (request, response) => {
    if (request.url === '/health') {
      response.writeHead(200).end('ok');
      return;
    }
    if (request.method === 'GET' && request.url === '/orders') {
      sendJson(response, 200, orders);
      return;
    }
    if (request.method === 'GET' && request.url === '/customers') {
      sendJson(response, 200, { customers: [...customers.values()] });
      return;
    }
    if (request.method === 'POST' && request.url === '/customers') {
      let payload;
      try { payload = await readJson(request); }
      catch { sendJson(response, 400, { error: 'expected valid JSON with at most 1 MiB of data' }); return; }
      const rows = Array.isArray(payload) ? payload : [payload];
      if (!rows.length || !rows.every(validCustomer)) {
        sendJson(response, 400, { error: 'customers require integer id and age, and string name and country' });
        return;
      }
      for (const customer of rows) customers.set(customer.id, customer);
      sendJson(response, 202, { accepted: rows.length });
      return;
    }
    sendJson(response, 404, { error: 'not found' });
  });
}

function sendJson(response, status, value) {
  response.writeHead(status, { 'content-type': 'application/json; charset=utf-8' });
  response.end(JSON.stringify(value));
}

async function readJson(request) {
  const chunks = [];
  let length = 0;
  for await (const chunk of request) {
    length += chunk.length;
    if (length > 1_048_576) throw new RangeError('request body is too large');
    chunks.push(chunk);
  }
  return JSON.parse(Buffer.concat(chunks).toString('utf8'));
}

function validCustomer(value) {
  return value !== null && typeof value === 'object' && !Array.isArray(value) &&
    Number.isSafeInteger(value.id) && Number.isSafeInteger(value.age) &&
    typeof value.name === 'string' && typeof value.country === 'string';
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url))
  createSampleApiServer().listen(8081, '0.0.0.0');
