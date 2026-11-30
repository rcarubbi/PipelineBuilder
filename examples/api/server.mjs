import { createServer } from 'node:http';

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

createServer((request, response) => {
  if (request.url === '/health') {
    response.writeHead(200).end('ok');
    return;
  }
  if (request.method === 'GET' && request.url === '/orders') {
    response.writeHead(200, { 'content-type': 'application/json; charset=utf-8' });
    response.end(JSON.stringify(orders));
    return;
  }
  response.writeHead(404, { 'content-type': 'application/json; charset=utf-8' });
  response.end(JSON.stringify({ error: 'not found' }));
}).listen(8081, '0.0.0.0');
