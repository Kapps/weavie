/** The lines one press of a "More lines" band adds to a code excerpt. */
export const MORE_LINES = 20;

export const MORE_LINES_LABEL = "More lines";

/** The tooltip of the band on `side` of an excerpt. */
export const moreLinesTitle = (side: "above" | "below"): string =>
  `Show More Lines ${side === "above" ? "Above" : "Below"}`;
