import { useLayoutEffect, useRef } from "react";

// Re-mount (key) when the selected project/log changes. New content follows the
// bottom until the reader scrolls up; opening always starts at the latest event.
export function LogView({ text }: { text: string }) {
  const element = useRef<HTMLPreElement>(null);
  const follow = useRef(true);
  useLayoutEffect(() => {
    if (follow.current && element.current) element.current.scrollTop = element.current.scrollHeight;
  }, [text]);
  return <pre ref={element} className="log" tabIndex={0} onScroll={event => {
    const node = event.currentTarget;
    follow.current = node.scrollTop + node.clientHeight >= node.scrollHeight - 8;
  }}>{text}</pre>;
}
