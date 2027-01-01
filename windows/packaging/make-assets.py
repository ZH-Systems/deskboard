"""Build original geometric application icons."""
from pathlib import Path
import struct,zlib
def png_bytes(n):
    def chunk(t,d):
        return struct.pack('!I',len(d))+t+d+struct.pack('!I',zlib.crc32(t+d)&0xffffffff)
    pixels=bytearray()
    for y in range(n):
        pixels.append(0)
        for x in range(n):
            u,v=x/n,y/n
            z=(.23<u<.77 and (.23<v<.35 or .65<v<.77 or abs(u-(1-v))<.065 and .30<v<.70))
            pixels.extend((98,199,237) if z else (16,21,31))
    return b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',struct.pack('!IIBBBBB',n,n,8,2,0,0,0))+chunk(b'IDAT',zlib.compress(pixels))+chunk(b'IEND',b'')
if __name__=='__main__':
    import sys
    out=Path(sys.argv[1]);out.mkdir(parents=True,exist_ok=True)
    for name,n in [('StoreLogo',50),('Square150x150Logo',150),('Square44x44Logo',44)]: (out/(name+'.png')).write_bytes(png_bytes(n))
    # ICO container with an embedded 32x32 PNG; suitable for the notification area.
    icon=png_bytes(32)
    (out/'ZatchTray.ico').write_bytes(struct.pack('<HHHBBBBHHII',0,1,1,32,32,0,0,1,32,len(icon),22)+icon)
