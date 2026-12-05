import { readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Page } from "@playwright/test";
import { clickIntoEditor, openFile } from "../harness/actions";
import { expect, test } from "../harness/fixtures";

test.use({ markdownView: "preview" });

const preview = (page: Page) => page.locator(".editor-preview-body");
const input = (page: Page) => page.locator(".wv-preview-block-input");

// The block edit is one undo step on the same working copy, reachable from the rendered view.
test("undo from the preview reverts a block edit", async ({ page }) => {
  await openFile(page, "README.md");

  page.on("console", m=>{ if(m.text().startsWith("MD_UNDO ")) console.log(m.text()); });
  await page.evaluate(()=>{
    const ed=window.__WEAVIE_EDITOR__;
    const model=ed.getModel();
    const svc=ed._codeEditorService;
    function state(...bits) {
      const elem=document.activeElement;
      console.log("MD_UNDO "+ JSON.stringify([Math.round(performance.now()), ...bits, elem?.nodeName,elem?.className, elem?.closest(".editor-preview")!==null,model.canUndo(), model.getVersionId(), model.getValue().includes("undone"),svc?.getActiveCodeEditor()?.getModel()?.uri.path?.split("/").pop(),svc?.getFocusedCodeEditor()?.getModel()?.uri.path?.split("/").pop()]));
    }
    for(const event of ["focusin","focusout","keydown","keyup"]) window.addEventListener(event,e=>{if(e.key && !["Control","Meta","Escape","z"].includes(e.key))return;state(event,e.key,e.target?.className);},true);
    window.addEventListener("keydown",e=>{if(e.key==="z"){state("keydown-end",e.defaultPrevented); setTimeout(()=>state("next-task"),0);}},false);
    for(const name of ["undo","redo","pushStackElement","setValue"]) {
       const fn=model[name]; model[name]=function(...args){state("model."+name); return fn.apply(this,args);};
    }
    const old=ed.trigger;ed.trigger=function(source,id,...args){state("editor.trigger",source,id);return old.call(this,source,id,...args);};
    const cmd=ed._commandService; if(cmd){const fn=cmd.executeCommand;cmd.executeCommand=function(id,...args){if(["undo","redo"].includes(id))state("command",id);return fn.call(this,id,...args);};}
    const dom=document.execCommand;document.execCommand=function(...args){state("document.execCommand",args[0]);return dom.apply(this,args);};
    model.onDidChangeContent(e=> state("change", e.isUndoing, e.isRedoing, e.isFlush));
    state("installed");
  });

  await preview(page).locator("strong").click();
  await input(page).press("End");
  await input(page).pressSequentially(" undone");
  await page.keyboard.press("Escape");
  await expect(preview(page)).toContainText("undone");

  await page.keyboard.press("ControlOrMeta+z");
  await expect(preview(page)).not.toContainText("undone");
  await expect(preview(page).locator("strong")).toHaveText("world");
});

