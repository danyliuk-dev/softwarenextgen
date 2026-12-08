"use strict";
let deviceChallenge, deviceInbox = new Set(), pollingDirectory = false;
async function deviceRequest(action, body={}) {
    const response = await fetch("/api/meet/devices/"+action,{
        method:"POST",headers:{"Content-Type":"application/json","X-Meet-Device":"1"},
        credentials:"same-origin",cache:"no-store",body:JSON.stringify(body)
    });
    if (!response.ok) throw Error(response.status===429 ? "Please wait before requesting another code." :
        response.status===401 || response.status===403 ? "Verify this device using the invited email address." : "Device service unavailable.");
    return response.status===204 ? {} : response.json();
}
const directoryStatus = text => el("directory-status").textContent=text;
async function refreshDirectory() {
    if (pollingDirectory || !localStorage.getItem("meet-device-enrolled")) return;
    pollingDirectory=true;
    try {
        const data=await deviceRequest("status");
        el("enroll-device").hidden=true;
        el("forget-device").hidden=false;
        el("presence-setting").hidden=false;el("presence-enabled").checked=data.sharePresence;
        directoryStatus(data.email);
        el("my-devices").replaceChildren(...data.devices.map(device=>{
            const p=document.createElement("p");p.textContent=device.name+" · "+(device.online?"Online":"Offline");return p;
        }));
        el("device-inbox").replaceChildren(...data.invitations.map(offer=>{
            const row=document.createElement("p"),join=document.createElement("a"),dismiss=document.createElement("button");
            join.href=offer.link;join.textContent="Join invitation from "+offer.sender;
            if(session) {join.target="_blank";join.rel="noopener";}
            dismiss.textContent="Dismiss";
            dismiss.onclick=async()=>{try {await deviceRequest("dismiss",{id:offer.id});await refreshDirectory();}catch(e){directoryStatus(e.message);}};
            row.append(join,dismiss);return row;
        }));
        if(data.invitations.some(o=>!deviceInbox.has(o.id)) && !session && !el("directory-dialog").open) {
            el("directory-dialog").showModal();
            // Browsers can require a prior user gesture for audible notifications.
            try {
                const audio=new AudioContext(),note=audio.createOscillator(),gain=audio.createGain();
                gain.gain.value=.08;note.connect(gain).connect(audio.destination);note.start();note.stop(audio.currentTime+.18);
                note.onended=()=>audio.close();
            } catch {}
        }
        deviceInbox=new Set(data.invitations.map(o=>o.id));
    } catch(e) {directoryStatus(e.message);} finally {pollingDirectory=false;}
}
el("show-directory").onclick=()=>{el("directory-dialog").showModal();refreshDirectory();};
el("directory-enroll").onclick=async()=>{
    try {
        const reply=await deviceRequest("enroll",{email:el("directory-email").value,name:el("directory-name").value});
        deviceChallenge=reply.challenge;el("directory-verify-form").hidden=false;directoryStatus("Check your email for the verification code.");
    }catch(e){directoryStatus(e.message);}
};
el("directory-verify").onclick=async()=>{
    try {
        await deviceRequest("confirm?browser=1",{challenge:deviceChallenge,code:el("directory-code").value.trim()});
        localStorage.setItem("meet-device-enrolled","1");el("directory-code").value="";await refreshDirectory();
    }catch(e){directoryStatus(e.message);}
};
el("presence-enabled").onchange=async event=>{
    try {await deviceRequest("presence",{visible:event.target.checked});}catch(error){directoryStatus(error.message);await refreshDirectory();}
};
el("forget-device").onclick=async()=>{
    try {await deviceRequest("forget");localStorage.removeItem("meet-device-enrolled");location.reload();}
    catch(e){directoryStatus(e.message);}
};
setInterval(refreshDirectory,30000);
refreshDirectory();
