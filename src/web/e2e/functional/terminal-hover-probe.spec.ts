import {writeFile} from "node:fs/promises";
import {join} from "node:path";
import {expect,test} from "../harness/fixtures";
const url="https://example.test/report";
test.use({fakeScript:{steps:[
 {op:"waitFile",path:"{{WORKSPACE}}/.ready-marker"},
 {op:"print",text:"\x1b[4;1H\x1b[2KWorking on report"},
 {op:"waitFile",path:"{{WORKSPACE}}/.ready-link"},
 {op:"print",text:"\x1b[4;1H\x1b[2K"+url},
 {op:"waitFile",path:"{{WORKSPACE}}/.end-test"},
]}});
test("link printed on the hovered row",async({page,weavie})=>{
 const host=page.locator('.terminal-surface[data-kind="terminal:claude"] .term-host:not(.hidden)');
 const screen=host.locator(".xterm-screen");
 const line=(text:string)=>screen.evaluate((screen,needle)=>{
   const term=Object.values(window.__WEAVIE_TERMINALS__??{}).find(t=>t.element?.contains(screen))!;
   const b=term.buffer.active;
   for(let y=0;y<term.rows;y++){
     if(b.getLine(y+b.viewportY)?.translateToString(true)===needle){
       const box=screen.getBoundingClientRect();
       return {x:box.left+1.5*box.width/term.cols,y:box.top+(y+0.5)*box.height/term.rows,w:box.width/term.cols};
     }
   }
   return null;
 },text);
 const signal=(filename:string)=>writeFile(join(weavie.workspace,filename),"");
 await expect(screen).toBeVisible();
 await signal(".ready-marker");
 await expect.poll(()=>line("Working on report")).not.toBeNull();
 const pos=(await line("Working on report"))!;
 await page.mouse.move(pos.x,pos.y);
 await expect(host.locator(".xterm-cursor-pointer")).toHaveCount(0);
 await signal(".ready-link");
 await expect.poll(()=>line(url)).not.toBeNull();
 const linkPos=(await line(url))!;
 console.log("Before and after",pos,linkPos); expect(linkPos).toEqual(pos);
 if(process.env.ROW_CONTROL==="leave")await page.mouse.move(pos.x,pos.y+24);
 await page.mouse.move(pos.x+3*pos.w,pos.y);
 await expect(host.locator(".xterm-cursor-pointer")).toHaveCount(1,{timeout:3500});
 await page.mouse.click(pos.x+3*pos.w,pos.y,{button:"right"});
 await expect(page.getByText("Open in Weavie",{exact:true})).toBeVisible();
});
