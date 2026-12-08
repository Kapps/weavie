/** The row a menu opens on: the current value's, else the first that can be picked, else the first. */
export function initialOptionIndex(
  options: readonly { id: string; unavailable?: boolean }[],
  value: string,
): number {
  const current = options.findIndex((option) => option.id === value);
  if (current >= 0) return current;
  return Math.max(
    0,
    options.findIndex((option) => option.unavailable !== true),
  );
}
