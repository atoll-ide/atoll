"""Rough IL dump of .NET methods: for each method whose "Type::Method" name contains the filter, lists
the calls, fields, strings and constants it uses (opcodes without operands are shown as "op XX").
Enough to see how a library works inside when there are no sources (e.g. where a control reads colors).
Usage: python3 -I dnil.py <assembly.dll> [Type::Method-filter]"""
import struct, sys

ELEM = {0x01:'void',0x02:'bool',0x03:'char',0x04:'sbyte',0x05:'byte',0x06:'short',0x07:'ushort',0x08:'int',0x09:'uint',
        0x0a:'long',0x0b:'ulong',0x0c:'float',0x0d:'double',0x0e:'string',0x18:'IntPtr',0x19:'UIntPtr',0x1c:'object'}

def main(path, flt=None):
    data = open(path,'rb').read()
    pe = struct.unpack_from('<I', data, 0x3c)[0]
    nsec = struct.unpack_from('<H', data, pe+6)[0]
    optsize = struct.unpack_from('<H', data, pe+20)[0]
    opt = pe+24
    magic = struct.unpack_from('<H', data, opt)[0]
    ddir = opt + (96 if magic == 0x10b else 112)
    cli_rva = struct.unpack_from('<I', data, ddir+14*8)[0]
    secs = []
    so = opt+optsize
    for i in range(nsec):
        vsize, va, rsize, rptr = struct.unpack_from('<IIII', data, so+i*40+8)
        secs.append((va, max(vsize,rsize), rptr))
    def off(rva):
        for va, sz, rp in secs:
            if va <= rva < va+sz: return rva-va+rp
        raise ValueError(hex(rva))
    cli = off(cli_rva)
    md_rva = struct.unpack_from('<I', data, cli+8)[0]
    md = off(md_rva)
    vlen = struct.unpack_from('<I', data, md+12)[0]
    p = md+16+vlen
    nstreams = struct.unpack_from('<H', data, p+2)[0]; p += 4
    streams = {}
    for _ in range(nstreams):
        o, s = struct.unpack_from('<II', data, p); p += 8
        e = data.index(b'\0', p); name = data[p:e].decode(); p = (e+4) & ~3
        streams[name] = (md+o, s)
    tpos = streams.get('#~', streams.get('#-'))[0]
    heap = data[tpos+6]
    sbig, gbig, bbig = heap&1, heap&2, heap&4
    valid = struct.unpack_from('<Q', data, tpos+8)[0]
    q = tpos+24
    rows = [0]*64
    for i in range(64):
        if valid >> i & 1:
            rows[i] = struct.unpack_from('<I', data, q)[0]; q += 4
    S = 4 if sbig else 2; G = 4 if gbig else 2; B = 4 if bbig else 2
    def idx(t): return 4 if rows[t] > 0xffff else 2
    def coded(tabs, bits):
        return 4 if max(rows[t] for t in tabs) >= (1 << (16-bits)) else 2
    TDOR = coded([2,1,0x1b],2); HasConst = coded([4,8,0x17],2)
    HasCA = coded([6,4,1,2,8,9,10,0,14,0x17,0x14,0x11,0x1a,0x1b,0x20,0x23,0x26,0x27,0x28,0x2a,0x2c,0x2b],5)
    HasFM = coded([4,8],1); HasDS = coded([2,6,0x20],2); MRP = coded([2,1,0x1a,6,0x1b],3)
    HasSem = coded([0x14,0x17],1); MDOR = coded([6,10],1); MF = coded([4,6],1)
    Impl = coded([0x26,0x23,0x27],2); CAT = coded([6,10],3); RS = coded([0,0x1a,0x23,1],2); TOMD=coded([2,6],1)
    sizes = {
        0x00: 2+S+G+G+G, 0x01: RS+S+S, 0x02: 4+S+S+TDOR+idx(4)+idx(6), 0x03: idx(4), 0x04: 2+S+B,
        0x05: idx(6), 0x06: 4+2+2+S+B+idx(8), 0x07: idx(8), 0x08: 2+2+S, 0x09: idx(2)+TDOR,
        0x0a: MRP+S+B, 0x0b: 2+HasConst+B, 0x0c: HasCA+CAT+B, 0x0d: HasFM+B, 0x0e: 2+HasDS+B,
        0x0f: 2+4+idx(2), 0x10: 4+idx(4), 0x11: B, 0x12: idx(2)+idx(0x14), 0x13: idx(0x14),
        0x14: 2+S+TDOR, 0x15: idx(2)+idx(0x17), 0x16: idx(0x17), 0x17: 2+S+B, 0x18: 2+idx(6)+HasSem,
    }
    tstart = {}
    cur = q
    for t in range(0x19):
        tstart[t] = cur
        cur += rows[t]*sizes.get(t,0)
    sh = streams['#Strings'][0]; bh = streams['#Blob'][0]
    def rd(o, n): return struct.unpack_from('<I' if n == 4 else '<H', data, o)[0]
    def string(i):
        e = data.index(b'\0', sh+i); return data[sh+i:e].decode('utf-8','replace')
    def blob(i):
        o = bh+i; b = data[o]
        if b & 0x80 == 0: n = b; o += 1
        elif b & 0xc0 == 0x80: n = ((b & 0x3f) << 8) | data[o+1]; o += 2
        else: n = ((b & 0x1f) << 24) | (data[o+1] << 16) | (data[o+2] << 8) | data[o+3]; o += 4
        return data[o:o+n]
    def row(t, i):  # 1-based
        return tstart[t] + (i-1)*sizes[t]
    # names for TypeDef / TypeRef / TypeSpec
    def typedef(i):
        o = row(2, i); fl = rd(o,4); o+=4; n = string(rd(o,S)); o+=S; ns = string(rd(o,S)); return fl, n, ns
    def typeref(i):
        o = row(1, i)+RS; n = string(rd(o,S)); ns = string(rd(o+S,S)); return n
    def tdor(v):
        tag = v & 3; i = v >> 2
        if tag == 0: return typedef(i)[1]
        if tag == 1: return typeref(i)
        return 'spec'
    def uncomp(b, p):
        x = b[p]
        if x & 0x80 == 0: return x, p+1
        if x & 0xc0 == 0x80: return ((x & 0x3f) << 8) | b[p+1], p+2
        return ((x & 0x1f) << 24) | (b[p+1] << 16) | (b[p+2] << 8) | b[p+3], p+4
    def ty(b, p):
        e = b[p]; p += 1
        if e in ELEM: return ELEM[e], p
        if e in (0x11, 0x12):
            v, p = uncomp(b, p); return tdor(v), p
        if e == 0x1d:
            t, p = ty(b, p); return t+'[]', p
        if e == 0x0f: t, p = ty(b, p); return t+'*', p
        if e == 0x10: t, p = ty(b, p); return 'ref '+t, p
        if e == 0x15:
            g, p = ty(b, p); n, p = uncomp(b, p); args=[]
            for _ in range(n):
                a, p = ty(b, p); args.append(a)
            return g.split('`')[0]+'<'+','.join(args)+'>', p
        if e in (0x13, 0x1e):
            n, p = uncomp(b, p); return ('T' if e == 0x13 else 'M')+str(n), p
        if e == 0x1f or e == 0x20:
            v, p = uncomp(b, p); return ty(b, p)
        if e == 0x41: return ty(b,p)
        return '?%x' % e, p
    def msig(b):
        p = 0; cc = b[p]; p += 1
        if cc & 0x10: _, p = uncomp(b, p)
        n, p = uncomp(b, p); ret, p = ty(b, p); ps = []
        for _ in range(n):
            t, p = ty(b, p); ps.append(t)
        return ret, ps
    def psig(b):
        p = 1; n, p = uncomp(b, p); t, p = ty(b, p); return t
    ntd = rows[2]
    def rng(t, colidx_off, i, target, total):
        o = row(2, i)+4+S+S+TDOR
        fl = rd(o, idx(4)); ml = rd(o+idx(4), idx(6))
        return fl, ml
    # params
    def param_name(i):
        o = row(8, i)+4; return string(rd(o, S))
    # property map
    pmap = {}
    for i in range(1, rows[0x15]+1):
        o = row(0x15, i); par = rd(o, idx(2)); start = rd(o+idx(2), idx(0x17)); pmap[par] = start
    pm_sorted = sorted(pmap.items(), key=lambda x: x[1])
    emap = {}
    for i in range(1, rows[0x12]+1):
        o = row(0x12, i); par = rd(o, idx(2)); start = rd(o+idx(2), idx(0x14)); emap[par] = start

    us = streams['#US'][0]
    def usstr(i):
        o=us+i; b=data[o]
        if b&0x80==0: n=b; o+=1
        elif b&0xc0==0x80: n=((b&0x3f)<<8)|data[o+1]; o+=2
        else: n=((b&0x1f)<<24)|(data[o+1]<<16)|(data[o+2]<<8)|data[o+3]; o+=4
        return data[o:o+n-1].decode('utf-16-le','replace')
    owner={}
    for i in range(1, ntd+1):
        o=row(2,i)+4+S+S+TDOR
        ml=rd(o+idx(4),idx(6)); ml_end = rd(row(2, i+1)+4+S+S+TDOR+idx(4), idx(6)) if i < ntd else rows[6]+1
        fl0=rd(o,idx(4)); fl_end= rd(row(2, i+1)+4+S+S+TDOR, idx(4)) if i<ntd else rows[4]+1
        for m in range(ml,ml_end): owner[('m',m)]=typedef(i)[1]
        for f in range(fl0,fl_end): owner[('f',f)]=typedef(i)[1]
    def tok(t):
        tb=t>>24; i=t&0xffffff
        try:
            if tb==0x06: return owner.get(('m',i),'?')+'::'+string(rd(row(6,i)+8,S))
            if tb==0x04: return owner.get(('f',i),'?')+'.'+string(rd(row(4,i)+2,S))
            if tb==0x0a:
                o=row(0x0a,i); c=rd(o,MRP); n=string(rd(o+MRP,S)); tag=c&7; j=c>>3
                p = typeref(j) if tag==1 else (typedef(j)[1] if tag==0 else 'x')
                return p+'::'+n
            if tb==0x01: return typeref(i)
            if tb==0x02: return typedef(i)[1]
            if tb==0x70: return repr(usstr(i))
        except Exception as e: return 'err'
        return hex(t)
    one={}
    for op in range(0x100): one[op]=0
    for op in [0x0e,0x0f,0x10,0x11,0x12,0x13,0x1f]+list(range(0x2b,0x38)) +[0xde]: one[op]=1
    for op in [0x20,0x22]: one[op]=4
    for op in [0x21,0x23]: one[op]=8
    for op in list(range(0x38,0x45))+[0xdd]: one[op]=4
    for op in [0x27,0x28,0x29,0x6f,0x70,0x71,0x72,0x73,0x74,0x75,0x79,0x7b,0x7c,0x7d,0x7e,0x7f,0x80,0x81,0x8c,0x8d,0x8f,0xa3,0xa4,0xa5,0xc2,0xc6,0xd0]: one[op]=-4
    two={0x06:-4,0x07:-4,0x09:2,0x0a:2,0x0b:2,0x0c:2,0x0d:2,0x0e:2,0x12:1,0x15:-4,0x16:-4,0x19:1,0x1c:-4,0x1d:-4}
    for m in range(1, rows[6]+1):
        mo=row(6,m); rva=rd(mo,4); name=string(rd(mo+8,S)); full=owner.get(('m',m),'?')+'::'+name
        if not rva or (flt and flt.lower() not in full.lower()): continue
        o=off(rva); h=data[o]
        if h&3==2: size=h>>2; p=o+1
        else: size=struct.unpack_from('<I',data,o+4)[0]; p=o+(data[o+1]>>4)*4
        end=p+size; out=[]
        while p<end:
            op=data[p]; p+=1
            if op==0xfe:
                op2=data[p]; p+=1; k=two.get(op2,0)
                if k==-4: out.append('fe%02x %s'%(op2,tok(struct.unpack_from('<I',data,p)[0]))); p+=4
                else: p+=abs(k)
                continue
            if op==0x45:
                n=struct.unpack_from('<I',data,p)[0]; p+=4+4*n; continue
            if op==0x20: out.append('ldc %d'%struct.unpack_from('<i',data,p)[0])
            if op==0x1f: out.append('ldc.s %d'%struct.unpack_from('<b',data,p)[0])
            if 0x16<=op<=0x1e: out.append('ldc %d'%(op-0x16))
            if not (op in one and one[op]==-4): out.append('op %02x'%op + (' %d'%data[p] if one[op]==1 else ''))
            k=one[op]
            if k==-4: out.append('%02x %s'%(op,tok(struct.unpack_from('<I',data,p)[0]))); p+=4
            else: p+=k
        print('\n##',full); print('\n'.join('   '+x for x in out))

if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2] if len(sys.argv) > 2 else None)
