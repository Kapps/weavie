/** What a failure says, for the person who meets it. */
export const errorMessage = (error: unknown): string =>
  error instanceof Error ? error.message : String(error);
