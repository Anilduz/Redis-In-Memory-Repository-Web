// Steady read load against one caching strategy.
//
//   k6 run -e STRATEGY=hybrid load/strategies.js
//   docker run --rm -i --network host -e STRATEGY=aside grafana/k6 run - < load/strategies.js
//
// Reads are spread over 100 products, so the first pass over each id is a miss and the rest are hits.
import http from 'k6/http';
import { check } from 'k6';

const BASE_URL = __ENV.BASE_URL || 'http://localhost:5000';
const STRATEGY = __ENV.STRATEGY || 'hybrid';

export const options = {
  vus: Number(__ENV.VUS || 50),
  duration: __ENV.DURATION || '20s',
  summaryTrendStats: ['avg', 'p(50)', 'p(95)', 'p(99)', 'max'],
  thresholds: {
    http_req_failed: ['rate<0.01'],
  },
};

export function setup() {
  http.post(`${BASE_URL}/stats/reset`);
  for (let id = 1; id <= 100; id++) {
    http.del(`${BASE_URL}/cache/products/${id}`);
  }
}

export default function () {
  const id = 1 + Math.floor(Math.random() * 100);
  const res = http.get(`${BASE_URL}/${STRATEGY}/products/${id}`, { tags: { strategy: STRATEGY } });
  check(res, { 'status is 200': (r) => r.status === 200 });
}

export function teardown() {
  const stats = http.get(`${BASE_URL}/stats`).json();
  console.log(`${STRATEGY}: ${JSON.stringify(stats.strategies[STRATEGY])}`);
}
