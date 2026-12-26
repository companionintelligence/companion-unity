// Repack only June's walk and speaking poses from the MIT Rocketbox animation set.
// Usage: node tools/museum-walk.mjs rocketbox-anims-female.glb /path/to/meshopt_decoder.module.js /tmp/JuneTour.bytes
import { readFileSync, writeFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const [source, decoder, output] = process.argv.slice(2);
if (!output) throw new Error('Supply the female GLB, Three.js Meshopt decoder module and a new output file.');
const file = readFileSync(source);
if (createHash('sha256').update(file).digest('hex') !== '27a7c5b08461ce8c714f4377c0464efb49f9240f8cb609933fc07d65c110f389')
  throw new Error('Expected Rocketbox female clips from ch-bas/rocketbox-threejs v0.1.3.');
const { MeshoptDecoder } = await import(pathToFileURL(resolve(decoder)).href);
await MeshoptDecoder.ready;
const size = file.readUInt32LE(12);
const bin = file.subarray(size+28);
const { nodes, bufferViews, accessors, animations } = JSON.parse(file.subarray(20,20+size));
const views = bufferViews.map(view => {
  const e=view.extensions.EXT_meshopt_compression;
  const buffer=new Uint8Array(view.byteLength);
  MeshoptDecoder.decodeGltfBuffer(buffer,e.count,e.byteStride,bin.subarray(e.byteOffset,e.byteOffset+e.byteLength),e.mode,e.filter);
  return buffer;
});

function readClip(name) {
  const clip=animations.find(a=>a.name===name);
  const result=new Map();
  for (const channel of clip.channels) {
    const name=nodes[channel.target.node].name.replace('Bip01 ','').replace('L ','Left').replace('R ','Right').replace('UpperArm','Arm');
    if (name==='LEye'||name==='REye') continue;
    const a=accessors[clip.samplers[channel.sampler].output];
    const cols=a.type==='VEC3'?3:4;
    const ArrayType=a.componentType===5122?Int16Array:Float32Array;
    const raw=new ArrayType(views[a.bufferView].buffer,a.byteOffset||0,a.count*cols);
    result.set(cols===3?'Position':name,Array.from({length:a.count},(_,i)=>
      Array.from(raw.subarray(i*cols,(i+1)*cols),x=>a.normalized?Math.max(-1,x/32767):x)));
  }
  return result;
}
const [start,stride,stop,talk]=['walk_start','stroll','walk_stop','talk'].map(readClip);
const tracks=new Map();
const arrival=165;
function align(q,reference) {
  return q.length===4 && q.reduce((d,x,i)=>d+x*reference[i],0)<0?q.map(x=>-x):q;
}

for(const [bone,first] of start) {
  // Preserve the captured forward travel, mirroring X into the same axes as glTFast.
  const position=bone==='Position';
  const frames=first.map(v=>v.slice());
  if(position) for(const v of frames) v[1]=.47*v[1]+.53*Math.max(.91,v[1]);
  for(const part of [stride,stride,stop]) {
    const z=frames.at(-1)[2];
    for (const v of part.get(bone).slice(1)) frames.push(position?[v[0],v[1],v[2]+z]:v);
  }
  const pin=position||bone==='Pelvis'||bone==='Spine'||/Thigh|Calf|Foot|Toe0/.test(bone);
  for (const v of talk.get(bone).slice(0,789)) frames.push((position||/Thigh|Calf|Foot|Toe0/.test(bone)) ? frames[arrival] : v);
  // Use a symmetric filter through the joins, never interpolate opposite quaternion signs.
  for (const seam of [28,112,arrival]) for(let pass=0;pass<3;pass++) {
    const old=frames.slice();
    for(let i=seam-3;i<=seam+3;i++) {
      const prev=align(old[i-1],old[i]),next=align(old[i+1],old[i]);
      frames[i]=old[i].map((v,k)=>(prev[k]+2*v+next[k])*.25);
    }
  }
  if(pin) frames.fill(frames[arrival],arrival);
  tracks.set(bone,frames.map(v=>{
    if (position) return [-v[0],v[1],v[2]];
    const norm=Math.hypot(...v);
    return [v[0],-v[1],-v[2],v[3]].map(s=>Math.round(32767*s/norm));
  }));
}

const names=Array.from(tracks.keys()).filter(n=>n!=='Position');
const count=tracks.get('Position').length;
const buffer=Buffer.alloc(10+names.reduce((sum,n)=>sum+1+n.length,0)+count*(12+names.length*8));
let off=buffer.write('JUN1');
for(const value of [names.length,count,arrival]) off=buffer.writeUInt16LE(value,off);
for(const name of names) {
  off=buffer.writeUInt8(name.length,off);
  off+=buffer.write(name,off);
}
for(let i=0;i<count;i++) {
  for(const v of tracks.get('Position')[i]) off=buffer.writeFloatLE(v,off);
  for(const name of names) for(const s of tracks.get(name)[i]) off=buffer.writeInt16LE(s,off);
}
if (off!==buffer.length) throw new Error('Unexpected packed size.');
writeFileSync(output,buffer,{flag:'wx'});
