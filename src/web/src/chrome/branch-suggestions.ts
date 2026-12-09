/** The branches containing the typed text (case-insensitive), minus an exact full match. */
export function branchesContaining(branches: string[], typed: string): string[] {
  const text = typed.trim();
  const q = text.toLowerCase();
  return branches.filter((b) => b !== text && b.toLowerCase().includes(q));
}

/** What a prompt suggests: nothing until something is typed, then the first few matching branches. */
export function branchSuggestions(branches: string[], typed: string): string[] {
  return typed.trim().length === 0 ? [] : branchesContaining(branches, typed).slice(0, 8);
}
