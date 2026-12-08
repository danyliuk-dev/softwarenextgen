"use strict";
function person(s,id) { return s.people?.find(p => p.id === id); }
function cohost(s) { const me=person(s,s.me); return !!(me?.host || me?.cohost); }
function canControl(s,p) {
    return !!p?.sharing && !p.window && p.controller === s.me;
}
function clipboardPair(s,id) {
    const p = person(s,id);
    return p?.clipboard && canControl(s,p);
}
function validClip(text) {
    return typeof text === "string" && text.length > 0 && !text.includes("\0") && nrBytes(text).length <= 65536;
}
function clearClipboardOffer(s) {
    s.clip = null;
    el("clip-offer").hidden = true;
}
function offerClipboard(s,event) {
    if (!clipboardPair(s,event.from) || !validClip(event.text)) return;
    s.clip = {from:event.from,text:event.text};
    el("clip-offer").querySelector("span").textContent = "Clipboard text from " + s.names.get(event.from);
    el("clip-offer").hidden = false;
}
el("clip-dismiss").onclick = () => { if (session) clearClipboardOffer(session); };
el("clip-copy").onclick = async () => {
    const s = session;
    if (!s?.clip || !clipboardPair(s,s.clip.from)) return;
    const offer = s.clip;
    try {
        await navigator.clipboard.writeText(offer.text);
        if (session === s && s.clip === offer) { clearClipboardOffer(s); statusText("Copied to clipboard."); }
    } catch { if (session === s) statusText("The browser could not write to your clipboard."); }
};
function addPeerActions(s,p,item) {
    if (p.id === s.me) return;
    const menu = document.createElement("details");
    menu.className = "peer-menu";
    const summary = document.createElement("summary");
    summary.textContent = "Actions";
    summary.ariaLabel = "Actions for " + p.name;
    menu.append(summary);
    function action(label,run) {
        const btn = document.createElement("button");
        btn.textContent = label;
        btn.onclick = () => { menu.open = false; if (session === s) run(); };
        menu.append(btn);
    }
    if (person(s,s.me)?.host && p.supportsRoles) action(p.cohost ? "Remove co-host" : "Make co-host",
        () => send(s,{type:"setCoHost",to:p.id,on:!p.cohost}));
    if (person(s,s.me)?.host && !p.sharing) action("Start private assistance",()=>send(s,{type:"offerHelp",to:p.id}));
    if (cohost(s)) action("Mute microphone",() => send(s,{type:"mutePeer",to:p.id}));
    if (person(s,s.me)?.host) action("Remove participant",() => {
        if (confirm("Remove " + p.name + " from this meeting?")) send(s,{type:"removePeer",to:p.id});
    });
    if (p.support && p.controller === s.me) action("Read remote clipboard",() => send(s,{type:"clipboardRead",to:p.id}));
    if (p.support && p.controller === s.me) action("Browse remote files",()=>openFiles(s,p.id));
    if (p.files) action("Send file",() => {
        chooseFile(s,[p.id]);
    });
    if (p.sharing && !p.window && !canControl(s,p) && (p.host || p.id === 0 || p.cohost || cohost(s))) {
        action("Request control",() => {
            el("watch").value = String(p.id);
            selectView(false);
            send(s,{type:"request",to:p.id});
            statusText("Control requested from " + p.name + ".");
        });
    }
    if (clipboardPair(s,p.id) && navigator.clipboard?.readText) action("Send clipboard text",async () => {
        try {
            const text = await navigator.clipboard.readText();
            if (session !== s || !clipboardPair(s,p.id)) return;
            if (!validClip(text)) return statusText("Choose non-empty clipboard text of up to 64 KiB.");
            send(s,{type:"clipboard",to:p.id,text});
        } catch { if (session === s) statusText("The browser could not read your clipboard."); }
    });
    if (menu.childElementCount > 1) item.append(menu);
}
function chooseFile(s,recipients,chat=false,directory) {
    const picker = el("file-picker");
    const transfers = s.files;
    picker.value = "";
    picker.onchange = () => {
        const file = picker.files[0];
        picker.value = "";
        picker.onchange = null;
        if (!file || session !== s || s.files !== transfers) return;
        const peers = recipients.filter(id => person(s,id)?.files);
        if (!peers.length) return statusText("Recipients have left the meeting.");
        if (!transfers.roomFor(file.size,file,peers.length))
            return statusText("The file exceeds the meeting transfer limit.");
        for (const peer of peers) transfers.offer(peer,file,chat,directory);
    };
    picker.click();
}
el("attach-chat").onclick = () => {
    const s = session;
    if (s?.visible) chooseFile(s,s.people.filter(p => p.id !== s.me && p.files).map(p => p.id),true);
};
el("copy-invite").onclick = async () => {
    const s = session;
    if (!s || !cohost(s)) return;
    try { await navigator.clipboard.writeText(location.href); if (session === s) statusText("Invitation link copied."); }
    catch { if (session === s) statusText("Copy the invitation link from the address bar."); }
};
el("email-invite").onclick = () => {
    const s = session;
    if (!s || !cohost(s)) return;
    const recipient = window.prompt("Email invitation to")?.trim();
    if (!recipient) return;
    const email = document.createElement("input");
    email.type = "email"; email.value = recipient;
    if (recipient.length > 254 || !email.validity.valid) return statusText("Enter a valid email address.");
    send(s,{type:"delegateInvite",recipient});
};
el("end-meeting").onclick = () => {
    if (session && cohost(session) && window.confirm("End this meeting for everyone?")) send(session,{type:"endForAll"});
};
function openFiles(s,peer) {
    s.browsing=peer;
    const dialog=el("remote-files");
    if (!dialog.open) dialog.showModal();
    listFiles(s,null);
}
function listFiles(s,path) {
    el("remote-entries").replaceChildren();
    el("remote-path").textContent="Loading…";
    s.remoteFolder=null;
    send(s,{type:"browseFiles",to:s.browsing,request:{action:"list",path}});
}
function fileListing(s,event) {
    if(!el("remote-files").open || s.browsing!==event.from || person(s,event.from)?.controller!==s.me) return;
    const folder=event.listing;
    if(folder.error) {el("remote-path").textContent=folder.error;return;}
    s.remoteFolder=folder;
    el("remote-path").textContent=folder.path+(folder.truncated?" (partial listing)":"");
    el("remote-entries").replaceChildren(...folder.entries.map(entry=>{
        const btn=document.createElement("button");
        btn.textContent=(entry.directory?"Open ":"Download ")+entry.name;
        btn.onclick=()=>entry.directory?listFiles(s,entry.path):send(s,{type:"browseFiles",to:s.browsing,request:{action:"download",path:entry.path}});
        return btn;
    }));
}
el("remote-home").onclick=()=>listFiles(session,null);
el("remote-up").onclick=()=>session.remoteFolder?.parent && listFiles(session,session.remoteFolder.parent);
el("remote-refresh").onclick=()=>listFiles(session,session.remoteFolder?.path);
el("remote-upload").onclick=()=>session.remoteFolder && chooseFile(session,[session.browsing],false,session.remoteFolder.path);
function syncCollaboration(s) {
    if(el("remote-files").open && person(s,s.browsing)?.controller!==s.me) el("remote-files").close();
    el("attach-chat").disabled = !s.people.some(p => p.id !== s.me && p.files);
    el("my-role").textContent = person(s,s.me)?.host ? "Host" : cohost(s) ? "Co-host" : "Guest";
    el("email-invite").disabled = !person(s,0);
    el("host-actions").hidden = !cohost(s);
    if (!cohost(s)) el("host-actions").open = false;
    const control = canControl(s,person(s,s.watching));
    if (!control || s.controlTarget !== s.watching) {
        releaseControl(s);
        s.controlEnabled = false;
    }
    s.controlTarget = control ? s.watching : null;
    el("control-mode").hidden = !control;
    el("control-mode").textContent = s.controlEnabled ? "Pause control" : "Control screen";
    const surface = el("surface");
    surface.classList.toggle("control",control && !!s.controlEnabled);
    surface.tabIndex = control && s.controlEnabled ? 0 : -1;
    surface.ariaLabel = control ? "Shared screen. Click to control." : "Shared screen";
    if (s.clip && !clipboardPair(s,s.clip.from)) clearClipboardOffer(s);
    s.files.prune();
}
function drawPointer(s) {
    const pointer = el("presenter-pointer"), xy = s.pointer;
    const valid = Array.isArray(xy) && xy.length === 2 && xy.every(n => Number.isInteger(n) && n >= 0 && n <= 65535);
    const hidden = !valid || el("frame").hidden || !el("frame").naturalWidth;
    pointer.toggleAttribute("hidden",hidden);
    if (hidden) return;
    pointer.style.left = `calc(${100*xy[0]/65535}% - ${xy[0]/65535}px)`;
    pointer.style.top = `calc(${100*xy[1]/65535}% - ${xy[1]/65535}px)`;
}
const surface = el("surface");
el("frame").onload = () => {
    const frame = el("frame");
    if (!session || frame.hidden || !frame.naturalHeight) return;
    surface.style.setProperty("--aspect",frame.naturalWidth/frame.naturalHeight);
    const receipt = session.frameReceipt;
    if (receipt && receipt.peer === session.watching) {
        clearTimeout(session.frameDeadline);
        session.frameReceipt = null;recoverPresenter=null;el("skip-recovery").hidden=true;
        statusText(session.attempt ? "Reconnected" : "Connected");
        session.attempt = 0;
        if (Number.isSafeInteger(receipt.seq)) send(session,{type:"screenAck",peer:receipt.peer,seq:receipt.seq});
    }
    drawPointer(session);
};
el("frame").onerror=()=>{
    const s=session, receipt=s?.frameReceipt;
    if(receipt && receipt.peer===s.watching && Number.isSafeInteger(receipt.seq)) {
        s.frameReceipt=null; send(s,{type:"screenAck",peer:receipt.peer,seq:receipt.seq});
    }
};
function releaseControl(s) {
    if (s.inputPeer != null) send(s,{type:"input",to:s.inputPeer,input:{type:"release"}});
    s.inputPeer = null;
    s.heldKeys?.clear();
    s.pointerHeld = false;
}
function inputCommand(input) {
    const s = session;
    if (!s || !canControl(s,person(s,s.watching)) || el("frame").hidden) return;
    s.inputPeer = s.watching;
    send(s,{type:"input",to:s.watching,input});
}
el("control-mode").onclick = () => {
    const s = session;
    if (!s || !canControl(s,person(s,s.watching))) return;
    releaseControl(s);
    s.controlEnabled = !s.controlEnabled;
    syncCollaboration(s);
    if (s.controlEnabled) surface.focus();
};
function controlling() { return session?.controlEnabled && canControl(session,person(session,session.watching)) && !el("frame").hidden; }
function movePointer(e) {
    const r = surface.getBoundingClientRect();
    if (r.width && r.height) inputCommand({type:"move",
        x:Math.max(0,Math.min(1,(e.clientX-r.left)/Math.max(1,r.width-1))),
        y:Math.max(0,Math.min(1,(e.clientY-r.top)/Math.max(1,r.height-1)))});
}
surface.onpointermove = e => {
    if (!controlling() || session.pending > 4) return;
    const now = performance.now();
    if (now - (session.lastMove || 0) < 25) return;
    session.lastMove = now;
    movePointer(e);
};
surface.onpointerdown = e => {
    if (!controlling() || e.button > 2) return;
    e.preventDefault(); surface.focus(); surface.setPointerCapture(e.pointerId);
    session.pointerHeld = true;
    movePointer(e); inputCommand({type:"button",button:e.button,down:true});
};
surface.onpointerup = e => {
    if (!controlling() || e.button > 2) return;
    session.pointerHeld = !!e.buttons;
    movePointer(e); inputCommand({type:"button",button:e.button,down:false});
};
surface.oncontextmenu = e => { if (controlling()) e.preventDefault(); };
surface.addEventListener("wheel",e => {
    if (!controlling() || !e.deltaY) return;
    e.preventDefault(); movePointer(e); inputCommand({type:"scroll",delta:3*Math.sign(e.deltaY)});
},{passive:false});
const remoteKey = /^(?:Enter|Escape|Backspace|Tab|Delete|Arrow(?:Left|Right|Up|Down)|Home|End|PageUp|PageDown|Shift|Control|Alt|Meta|F(?:[1-9]|1[0-2]))$/;
function keyInput(e) {
    if (!controlling() || (Array.from(e.key).length !== 1 && !remoteKey.test(e.key))) return;
    e.preventDefault();
    session.heldKeys ??= new Map();
    if (e.type === "keyup") {
        const key = session.heldKeys.get(e.code);
        if (key) inputCommand({type:"key",key,down:false});
        session.heldKeys.delete(e.code);
    } else if (!e.repeat && !session.heldKeys.has(e.code)) {
        const key = /^[A-Z]$/.test(e.key) ? e.key.toLowerCase() : e.key;
        session.heldKeys.set(e.code,key);
        inputCommand({type:"key",key,down:true});
    }
}
surface.onkeydown = surface.onkeyup = keyInput;
function releaseFocused() { if (session) releaseControl(session); }
surface.onblur = surface.onpointercancel = releaseFocused;
surface.onlostpointercapture = () => { if (session?.pointerHeld) releaseFocused(); };
window.addEventListener("blur",releaseFocused);
document.addEventListener("visibilitychange",() => { if (document.hidden) releaseFocused(); });
