try {
  rs.status();
} catch {
  rs.initiate({ _id: 'rs0', members: [{ _id: 0, host: 'mongodb:27017' }] });
}

let ready = false;
for (let attempt = 0; attempt < 60; attempt++) {
  try {
    if (db.hello().isWritablePrimary) {
      ready = true;
      break;
    }
  } catch { }
  sleep(1000);
}
if (!ready) throw new Error('MongoDB replica set did not elect a primary.');

const orders = db.getSiblingDB('sales_demo').demo_orders;
orders.deleteMany({});
orders.insertMany([
  { order_id: Long('1001'), region: 'North', order_total: NumberDecimal('1250.50') },
  { order_id: Long('1002'), region: 'South', order_total: NumberDecimal('875.00') },
  { order_id: Long('1003'), region: 'North', order_total: NumberDecimal('420.25') },
  { order_id: Long('1004'), region: 'West', order_total: NumberDecimal('2099.99') },
  { order_id: Long('1005'), region: 'South', order_total: NumberDecimal('315.75') },
  { order_id: Long('1006'), region: 'West', order_total: NumberDecimal('640.00') },
]);
