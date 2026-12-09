import { Asterisk } from "lucide-solid";
import type { JSX } from "solid-js";
import "./change-mark.css";

/** The small mark after a name whose values were changed: centred on the lowercase letters beside it. */
export function ChangeMark(): JSX.Element {
  return <Asterisk class="change-mark" aria-label="Changed" />;
}
