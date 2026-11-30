import { Fragment } from 'react';

const tokenPattern = /"(?:\\.|[^"\\])*"(?=\s*:)|"(?:\\.|[^"\\])*"|-?\b\d+(?:\.\d+)?(?:[eE][+-]?\d+)?|true|false|null|[{}\[\],:]/g;

export function JsonCode({ value }: { value: string }) {
  try { JSON.parse(value); } catch { return <>{value}</>; }

  const parts = [];
  let cursor = 0;
  for (const match of value.matchAll(tokenPattern)) {
    const token = match[0];
    const index = match.index!;
    if (index > cursor) parts.push(value.slice(cursor, index));
    const trailing = value.slice(index + token.length);
    const kind = token.startsWith('"')
      ? /^\s*:/.test(trailing) ? 'property' : 'string'
      : /^(?:true|false|null)$/.test(token) ? 'literal'
        : /^[{}\[\],:]$/.test(token) ? 'punctuation' : 'number';
    parts.push(<span className={`json-token json-token-${kind}`} key={index}>{token}</span>);
    cursor = index + token.length;
  }
  if (cursor < value.length) parts.push(value.slice(cursor));
  return <>{parts.map((part, index) => <Fragment key={index}>{part}</Fragment>)}</>;
}
