import { describe, expect, it } from "vitest";
import type { AgentChart } from "../bridge";
import { estimateEntrySize } from "./AgentPaneEstimate";
import { blockKey } from "./AgentPaneIdentity";
import { toAgentTranscript } from "./AgentPaneTestModel";
import { tableHeightEstimate } from "./agent-block-layout";
import { chartRangeSelection, wholeBlockSelection } from "./agent-block-selection";
import { chartOption } from "./agent-charts";
import { sourceRect } from "./agent-crop";
import { TableColumnWidths } from "./agent-table-columns";
import {
  cellText,
  commonValues,
  describeFilters,
  filterText,
  noFilter,
  passesFilter,
} from "./agent-table-model";

const chart: AgentChart = {
  kind: "area",
  x: { type: "time", label: "time" },
  y: { unit: "ms" },
  y2: { unit: "%" },
  series: [
    {
      name: "now",
      points: [
        [1000, 1],
        [2000, 2],
        [3000, 3],
      ],
    },
    {
      name: "24h ago",
      style: "comparison",
      points: [
        [1000, 4],
        [3000, 6],
      ],
    },
    { name: "errors", axis: "y2", points: [[2000, 0.5]] },
  ],
  thresholds: [{ label: "SLO", value: 2.5 }],
  bands: [{ label: "deploy", from: 1500, to: 2500 }],
};

const palette = {
  fg: "fg",
  dim: "dim",
  border: "border",
  bar: "bar",
  accent: "accent",
  bad: "bad",
  series: ["c1", "c2"],
  font: "font",
  size: 13,
};

describe("agent blocks", () => {
  it("draws a chart with no entrance animation, dim comparisons, and marks on their own axes", () => {
    const option = chartOption(chart, palette) as {
      animationDuration: number;
      animationDurationUpdate: number;
      series: {
        id: string;
        name?: string;
        color?: string;
        yAxisIndex: number;
        lineStyle?: { type: unknown };
        markLine?: { data: unknown[] };
        markArea?: { data: unknown[] };
      }[];
      yAxis: unknown[];
    };

    expect([option.animationDuration, option.animationDurationUpdate]).toEqual([0, 300]);
    expect(
      option.series.slice(0, 3).map((series) => [series.name, series.color, series.yAxisIndex]),
    ).toEqual([
      ["now", "c1", 0],
      ["24h ago", "dim", 0],
      ["errors", "c2", 1],
    ]);
    // Stable ids, so an update animates each series in place instead of rebuilding it.
    expect(option.series.map((series) => series.id)).toEqual([
      "series:now",
      "series:24h ago",
      "series:errors",
      "marks:y",
      "marks:y2",
    ]);
    expect(option.series[1]!.lineStyle!.type).toEqual([4, 3]);
    expect(option.yAxis).toHaveLength(2);
    expect(option.series[3]!.markLine!.data).toEqual([{ yAxis: 2.5, name: "SLO" }]);
    expect(option.series[3]!.markArea!.data).toHaveLength(1);
    expect(option.series[4]!.markLine!.data).toEqual([]);
  });

  it("draws one y axis when the wire sends y2 as null", () => {
    const option = chartOption(
      { ...chart, y2: null, series: chart.series.slice(0, 2) },
      palette,
    ) as {
      yAxis: unknown[];
      series: unknown[];
    };
    expect(option.yAxis).toHaveLength(1);
    expect(option.series).toHaveLength(3);
  });

  it("describes a selected range as the points inside it", () => {
    const selection = chartRangeSelection({ id: "p95", title: "p95" }, chart, 1500, 3000);
    expect(selection.text.split("\n")).toEqual([
      'Chart "p95" (p95), 1970-01-01T00:00:01.500Z to 1970-01-01T00:00:03.000Z',
      "time,now,24h ago,errors",
      "1970-01-01T00:00:02.000Z,2,,0.5",
      "1970-01-01T00:00:03.000Z,3,6,",
    ]);
    expect(selection.label).not.toContain("1970-01-01T");
  });

  it("maps a category brush's indices back to its categories", () => {
    const builds: AgentChart = {
      kind: "bar",
      x: { type: "category", label: "build" },
      series: [
        {
          name: "errors",
          points: [
            ["2691", 13],
            ["2692", 16],
            ["2693", 47],
          ],
        },
      ],
    };
    const selection = chartRangeSelection({ id: "e", title: "Errors" }, builds, 0.6, 2);
    expect(selection.label).toBe("Errors · 2692 to 2693");
    expect(selection.text.split("\n").slice(1)).toEqual(["build,errors", "2692,16", "2693,47"]);
  });

  it("projects a block row with a fixed estimate", () => {
    const [entry] = toAgentTranscript([
      {
        type: "item-completed",
        providerId: "fake",
        threadId: "t",
        turnId: "1",
        itemId: "tool:1",
        itemType: "block",
        category: "table",
        summary: "Errors",
        blockId: "errors",
      },
    ]);

    expect(entry).toMatchObject({
      kind: "block",
      label: "Table",
      summary: "Errors",
      block: { key: blockKey("fake", null, "errors"), kind: "table" },
    });
    expect(estimateEntrySize(entry)).toBe(tableHeightEstimate);
  });
});

describe("live table column widths", () => {
  it("fits the widest surviving grouped number after trims, skipped updates and replacement", () => {
    const widths = new TableColumnWidths();
    const table = (firstRowId: number, values: number[]) => ({
      replacementCount: 0,
      firstRowId,
      columns: [{ name: "Count", type: "number" as const }],
      rows: values.map((n) => [n]),
    });
    const minimum = (firstRowId: number, ...values: number[]) =>
      widths.tracks(table(firstRowId, values), true).minimum;
    const fits = (value: number) => `${cellText(table(0, []), 0, value).length + 2}ch + 12px`;
    expect(minimum(0, 1_234_567_890_123, -12_345_678_901, 7)).toContain(fits(1_234_567_890_123));
    expect(minimum(1, -12_345_678_901, 7, 6)).toContain(fits(-12_345_678_901));
    expect(minimum(3, 6, 1, 2)).toContain("8ch + 12px");
    expect(minimum(6, 123_456_789)).toContain(fits(123_456_789));
  });
});

describe("table column filters", () => {
  it("passes a cell on its phrase and picked values, and names both for the agent", () => {
    expect(passesFilter({ phrase: " Time ", values: [] }, "upstream timed out")).toBe(true);
    expect(passesFilter({ phrase: "", values: ["warn"] }, "error")).toBe(false);
    expect(commonValues(["a", "b", "b", "c", "b", "c"], ["a", "gone", "b"], 2)).toEqual([
      { value: "b", count: 3 },
      { value: "c", count: 2 },
      { value: "a", count: 1 },
      { value: "gone", count: 0 },
    ]);
    expect(
      describeFilters(
        ["level", "message", "ms"],
        new Map([
          ["gone", { phrase: "x", values: [] }],
          ["level", { phrase: "", values: ["error", "warn"] }],
          ["message", { phrase: "retry", values: [] }],
          ["ms", noFilter],
        ]),
      ),
    ).toBe('level is error or warn, message contains "retry"');
  });

  it("groups a number column's digits in the user's locale, and filters on it as written", () => {
    const table = {
      replacementCount: 0,
      firstRowId: 0,
      columns: [
        { name: "tokens", type: "number" as const },
        { name: "id", type: "text" as const },
      ],
      rows: [],
    };
    const group = new Intl.NumberFormat().formatToParts(1000).find((part) => part.type === "group");
    expect(cellText(table, 0, 18420311)).toBe(`18${group?.value}420${group?.value}311`);
    expect(cellText(table, 0, 2026)).toBe("2026");
    expect(cellText(table, 0, 0.000123456)).toMatch(/123456$/);
    expect(cellText(table, 0, 1e-25)).toBe("1e-25");
    expect(cellText(table, 0, 1e21)).toBe("1e+21");
    expect(cellText(table, 0, -0)).toBe("0");
    expect(cellText(table, 1, 18420311)).toBe("18420311");
    expect(cellText(table, 0, null)).toBe("");
    expect(filterText(table, 0, 18420311)).toBe("18420311");
    expect(filterText(table, 0, null)).toBe("");
  });
});

describe("sourceRect", () => {
  const frame = { width: 400, height: 200 };
  const natural = { width: 100, height: 100 };

  it("maps a box over a left-aligned letterboxed picture to its own pixels", () => {
    expect(
      sourceRect(frame, natural, { x: 0, y: 0.5 }, { x: 0, y: 0, width: 100, height: 100 }),
    ).toEqual({
      x: 0,
      y: 0,
      width: 50,
      height: 50,
    });
    expect(
      sourceRect(frame, natural, { x: 0.5, y: 0.5 }, { x: 100, y: 0, width: 100, height: 100 }),
    ).toEqual({
      x: 0,
      y: 0,
      width: 50,
      height: 50,
    });
  });

  it("refuses a box over the empty part of the frame", () => {
    expect(
      sourceRect(frame, natural, { x: 0, y: 0.5 }, { x: 300, y: 0, width: 80, height: 80 }),
    ).toBeNull();
  });
});

describe("block selections", () => {
  it("quotes CSV values and attaches every row of a whole table", () => {
    const selection = wholeBlockSelection({
      id: "errors",
      title: "Errors",
      table: {
        replacementCount: 0,
        firstRowId: 0,
        columns: [
          { name: "time", type: "time" },
          { name: "message", type: "text" },
        ],
        rows: [[0, 'timed out, "upstream"']],
      },
    });
    expect(selection.label).toBe("Errors · all 1 rows");
    expect(selection.text.split("\n")).toEqual([
      'Table "Errors" (errors), all 1 rows',
      "time,message",
      '1970-01-01T00:00:00.000Z,"timed out, ""upstream"""',
    ]);
  });
});

describe("whole-block selections", () => {
  it("attaches an empty time chart, and skips points without an x", () => {
    const empty = wholeBlockSelection({
      id: "e",
      title: "Empty",
      chart: { kind: "line", x: { type: "time" }, series: [{ name: "now", points: [] }] },
    });
    expect(empty.label).toBe("Empty · all 0 points");
    expect(empty.text.split("\n")).toEqual(['Chart "Empty" (e), all 0 points', "x,now"]);

    const gappy = wholeBlockSelection({
      id: "g",
      title: "Gappy",
      chart: {
        kind: "line",
        x: { type: "number" },
        series: [
          {
            name: "s",
            points: [
              [2, 20],
              [null, 5],
              [1, 10],
            ],
          },
        ],
      },
    });
    expect(gappy.text.split("\n").slice(1)).toEqual(["x,s", "1,10", "2,20"]);
  });
});
