namespace Vela.Http;

internal static partial class VelaSwagger
{
    public const string UiHtml = """
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Swagger UI</title>
        <link rel="icon" href="data:,">
        <style>
        :root{color-scheme:light;--ink:#17324f;--muted:#65758a;--line:#d8dee8;--green:#85ea2d;--panel:#fff;--soft:#f5f8fb;--get:#0f6fde;--post:#16883f;--put:#d97706;--delete:#c81e1e;--patch:#7c3aed}
        *{box-sizing:border-box}body{margin:0;font:14px/1.5 Inter,Segoe UI,system-ui,sans-serif;color:var(--ink);background:#eef3f8}
        header{background:#102a43;color:white;padding:18px 24px;box-shadow:0 2px 12px #102a4333}.bar{max-width:1180px;margin:auto;display:flex;gap:18px;align-items:center;flex-wrap:wrap}
        .brand{font-weight:800;font-size:22px;letter-spacing:.02em}.brand b{color:var(--green)}header input{flex:1;min-width:240px}
        input,textarea,select{border:1px solid #b8c4d4;border-radius:8px;padding:9px 11px;background:white;color:var(--ink)}textarea{width:100%;min-height:92px;font:13px Consolas,monospace}
        button{border:0;border-radius:8px;padding:9px 14px;font-weight:700;cursor:pointer;background:#e7edf5;color:var(--ink)}button.primary{background:var(--get);color:white}button.authorized{background:#ffe8a3}
        main{max-width:1180px;margin:24px auto;padding:0 16px 40px}.hero{background:var(--panel);border:1px solid var(--line);border-radius:16px;padding:24px;box-shadow:0 8px 25px #48658114}
        h1{font-size:30px;margin:0}.version{background:#e9f9dc;border-radius:999px;padding:2px 9px;font-size:12px;vertical-align:middle}.muted{color:var(--muted)}
        .tag{margin-top:22px}.tag h2{font-size:20px;border-bottom:2px solid var(--line);padding-bottom:6px}.op{background:white;border:1px solid var(--line);border-radius:12px;margin:10px 0;overflow:hidden}
        .summary{width:100%;display:flex;align-items:center;gap:12px;text-align:left;background:white;border-radius:0;padding:13px 15px}.summary:hover{background:var(--soft)}
        .method{min-width:76px;text-align:center;color:white;border-radius:6px;padding:5px 8px;font-weight:900}.get{background:var(--get)}.post{background:var(--post)}.put{background:var(--put)}.patch{background:var(--patch)}.delete{background:var(--delete)}
        .path{font:700 14px Consolas,monospace}.lock{margin-left:auto}.body{display:none;border-top:1px solid var(--line);padding:16px;background:var(--soft)}.op.open .body{display:block}
        pre{background:#102a43;color:#eef6ff;border-radius:10px;padding:14px;overflow:auto;white-space:pre-wrap}.row{display:flex;gap:10px;align-items:center;flex-wrap:wrap}.status{font-weight:800}.error{color:#b42318}
        dialog{border:1px solid var(--line);border-radius:16px;max-width:520px;width:92vw;padding:24px}dialog::backdrop{background:#102a4377}.empty{padding:34px;text-align:center;color:var(--muted)}
        @media(max-width:640px){.method{min-width:64px}.summary{align-items:flex-start;flex-wrap:wrap}.path{word-break:break-all}}
        </style>
        </head>
        <body>
        <header><div class="bar"><div class="brand"><b>Swagger</b> UI</div><input id="filter" type="search" placeholder="Filter by tag, path, or summary" aria-label="Filter operations"><button id="authorize" type="button">Authorize</button></div></header>
        <main>
          <section class="hero"><h1><span id="title">Loading API…</span> <span class="version" id="version"></span></h1><p id="description" class="muted"></p><p class="muted">OpenAPI document: <a href="/swagger/v1/swagger.json">/swagger/v1/swagger.json</a></p><p id="error" class="error"></p></section>
          <div id="operations"></div>
        </main>
        <dialog id="authDialog"><h2>Available authorizations</h2><p class="muted">BearerAuth (http, Bearer). The value stays only in this page's memory.</p><label>Value<br><input id="token" type="password" autocomplete="off" placeholder="Bearer token" style="width:100%"></label><div class="row" style="margin-top:16px"><button id="saveToken" class="primary" type="button">Authorize</button><button id="clearToken" type="button">Logout</button><button id="closeAuth" type="button">Close</button></div></dialog>
        <script>
        const state={token:"",spec:null};const methods=["get","post","put","patch","delete"];const $=id=>document.getElementById(id);
        function el(name,cls,text){const n=document.createElement(name);if(cls)n.className=cls;if(text!==undefined)n.textContent=text;return n}
        // Change only whitespace. Re-serializing parsed numbers can round Int64 and Decimal values.
        function prettyJson(text) {
          if (!/^\s*[\[{]/.test(text)) return text;
          try { JSON.parse(text); } catch { return text; }
          const tokens = /"(?:\\.|[^"\\])*"|\[\s*\]|\{\s*\}|[{}\[\],:]|[^\s{}\[\],:"]+/g;
          let output = "", indent = "";
          for (const [token] of text.matchAll(tokens)) {
            if (token === "{" || token === "[") {
              if (indent.length >= 256) return text;
              indent += "  ";
              output += token + "\n" + indent;
            } else if (token === "}" || token === "]") {
              indent = indent.slice(2);
              output += "\n" + indent + token;
            } else if (token === ",") output += ",\n" + indent;
            else if (token === ":") output += ": ";
            else output += token;
          }
          return output;
        }
        function exampleText(item){const media=item?.content?.["application/json"];const value=media?.example;return typeof value==="string"?prettyJson(value):value==null?"":JSON.stringify(value,null,2)}
        function responseExample(op){return exampleText(Object.entries(op.responses||{}).find(([status])=>status.startsWith("2"))?.[1])}
        function operations(){const out=[];for(const[path,item]of Object.entries(state.spec.paths||{}))for(const method of methods)if(item[method])out.push({path,method,op:item[method]});return out}
        function render(){const q=$("filter").value.trim().toLowerCase(),root=$("operations");root.replaceChildren();const groups=new Map();
          for(const item of operations()){const tag=(item.op.tags&&item.op.tags[0])||"Default",hay=`${tag} ${item.method} ${item.path} ${item.op.summary||""}`.toLowerCase();if(q&&!hay.includes(q))continue;if(!groups.has(tag))groups.set(tag,[]);groups.get(tag).push(item)}
          if(!groups.size){root.append(el("div","empty","No operations match the current filter."));return}
          for(const[tag,items]of[...groups].sort()){const section=el("section","tag");section.append(el("h2","",tag));for(const item of items)section.append(operationCard(item));root.append(section)}}
        function operationCard({path,method,op}){const card=el("article","op"),summary=el("button","summary");summary.type="button";summary.append(el("span",`method ${method}`,method.toUpperCase()),el("span","path",path),el("span","",op.summary||""));if(op.security)summary.append(el("span","lock","Bearer"));
          const body=el("div","body");if(op.description)body.append(el("p","",op.description));let request=null;
          const inputs=new Map(),queries=new Map();
          for(const param of op.parameters||[]){
            if(!["path","query"].includes(param.in))continue;
            const label=el("label","",param.name+" ("+param.in+")"),input=el("input");input.required=!!param.required;input.placeholder=param.name;
            if(param.in==="query"){input.type="number";input.min=param.schema.minimum;input.max=param.schema.maximum;input.placeholder=String(param.schema.default);queries.set(param.name,input)}else{inputs.set(param.name,input)}
            label.append(input);body.append(label)
          }
          if(op.requestBody){body.append(el("h3","","Request body"));request=el("textarea");request.value=exampleText(op.requestBody);request.placeholder='{"example":true}';body.append(request)}
          const ex=responseExample(op);if(ex){body.append(el("h3","","Example response"),el("pre","",ex))}
          const row=el("div","row"),tryButton=el("button","","Try it out"),exec=el("button","primary","Execute"),status=el("span","status");exec.style.display="none";row.append(tryButton,exec,status);body.append(row);
          const curl=el("pre"),output=el("pre");curl.style.display=output.style.display="none";body.append(el("h3","","Curl"),curl,el("h3","","Response"),output);
          summary.onclick=()=>card.classList.toggle("open");tryButton.onclick=()=>{const show=exec.style.display==="none";exec.style.display=show?"":"none";tryButton.textContent=show?"Cancel":"Try it out"};
          exec.onclick=async()=>{let target=path;for(const [key,input] of inputs){const value=input.value.trim();if(!value||value==="."||value===".."){status.textContent="Enter "+key;input.focus();return}target=target.replace("{"+key+"}",encodeURIComponent(value))}
            const params=new URLSearchParams();for(const [key,input] of queries){if(!input.reportValidity())return;if(input.value!=="")params.set(key,input.value)}
            if(params.size)target+="?"+params.toString();
            if(new URL(target,location.origin).origin!==location.origin){status.textContent="Invalid URL";return}
            status.textContent="Sending…";output.style.display=curl.style.display="";const headers={"Accept":"application/json"};let bodyText=request?request.value:undefined;if(bodyText!==undefined)headers["Content-Type"]="application/json";if(state.token)headers.Authorization=`Bearer ${state.token}`;
            curl.textContent=`curl -X ${method.toUpperCase()} "${location.origin}${target}"`+(state.token?` -H "Authorization: Bearer ***"`:"")+(bodyText?` -H "Content-Type: application/json" -d '${bodyText.replaceAll("'","'\\''")}'`:"");
            try{const response=await fetch(target,{method:method.toUpperCase(),redirect:"error",headers,body:["get","delete"].includes(method)?undefined:bodyText});const text=await response.text();status.textContent=`${response.status} ${response.statusText}`;output.textContent=prettyJson(text)||"(empty response)"}catch(error){status.textContent="Request failed";output.textContent=String(error)}};
          card.append(summary,body);return card}
        async function load(){try{const response=await fetch("/swagger/v1/swagger.json",{headers:{"Accept":"application/json"}});if(!response.ok)throw new Error(`HTTP ${response.status}`);state.spec=await response.json();$("title").textContent=state.spec.info?.title||"API";$("version").textContent=state.spec.info?.version||"";$("description").textContent=state.spec.info?.description||"";document.title=`${state.spec.info?.title||"API"} - Swagger UI`;render()}catch(error){$("title").textContent="Swagger UI";$("error").textContent=`Could not load the OpenAPI document: ${error}`}}
        $("filter").addEventListener("input",render);$("authorize").onclick=()=>$("authDialog").showModal();$("closeAuth").onclick=()=>$("authDialog").close();
        $("saveToken").onclick=()=>{state.token=$("token").value.trim();$("authorize").classList.toggle("authorized",!!state.token);$("authorize").textContent=state.token?"Authorized":"Authorize";$("authDialog").close()};
        $("clearToken").onclick=()=>{state.token="";$("token").value="";$("authorize").classList.remove("authorized");$("authorize").textContent="Authorize";$("authDialog").close()};load();
        </script>
        </body>
        </html>
        """;
}
