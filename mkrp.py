import re

JS = open(r'D:\DustinWeb\RoPlay.js', 'r', encoding='utf-8', errors='replace').read()
start = JS.index("define('Network/Packets/packets2022_len_main'")
nxt = JS.find("define('Network/Packets/packets2021_len_main'", start)
block = JS[start:nxt]
n = len(block)
PACKETVER = 20250716

tok_re = re.compile(
    r'if\(packetver>=(0x[0-9a-fA-F]+)\)\{'      # IF
    r'|\}else if\(packetver>=(0x[0-9a-fA-F]+)\)\{'  # ELSEIF
    r'|\}else\{'                                 # ELSE
    r'|\}'                                       # END
    r'|length_list\[(-?(?:0x[0-9a-fA-F]+|\d+))\]=(-?(?:0x[0-9a-fA-F]+|\d+));'  # ASSIGN
    r'|return length_list'                       # RETURN
)

def to_int(s):
    neg = s.startswith('-')
    if neg:
        s = s[1:]
    v = int(s, 16) if s.startswith('0x') else int(s)
    return -v if neg else v

# ---- lex ----
tokens = []
i = 0
while i < n:
    m = tok_re.match(block, i)
    if m:
        if m.group(1) is not None:
            tokens.append(('IF', to_int(m.group(1))))
        elif m.group(2) is not None:
            tokens.append(('ELSEIF', to_int(m.group(2))))
        elif m.group(0) == '}else{':
            tokens.append(('ELSE',))
        elif m.group(0) == '}':
            tokens.append(('END',))
        elif m.group(3) is not None:
            key, val = to_int(m.group(3)), to_int(m.group(4))
            tokens.append(('ASSIGN', key, val))
        else:
            tokens.append(('RETURN',))
        i = m.end()
        continue
    i += 1

# ---- parse/eval ----
table = {}
ti = [0]

def parse_stmts(active):
    while ti[0] < len(tokens):
        t = tokens[ti[0]]
        if t[0] == 'ASSIGN':
            if active:
                table[t[1]] = t[2]
            ti[0] += 1
        elif t[0] == 'IF':
            ti[0] += 1
            parse_ifchain(active, t[1])
        elif t[0] in ('RETURN',):
            ti[0] += 1
        elif t[0] in ('END', 'ELSEIF', 'ELSE'):
            return  # scope boundary: do NOT consume, caller handles it
        else:
            raise Exception('unexpected token: %r' % (t,))

def parse_ifchain(parent_active, cond):
    any_prev = False
    while True:
        # body of the current branch executes iff parent && previous branches failed && cond
        cond_effective = parent_active and (not any_prev) and cond
        old = ti[0]
        # The IF token for this branch was already consumed by the caller (or below).
        parse_stmts(cond_effective)
        t = tokens[ti[0]]
        if t[0] == 'ELSEIF':
            any_prev = True
            cond = t[1]
            ti[0] += 1
            continue
        elif t[0] == 'ELSE':
            cond = True
            any_prev = True
            ti[0] += 1
            parse_stmts(parent_active and not any_prev)
            assert tokens[ti[0]][0] == 'END'
            ti[0] += 1
            return
        elif t[0] == 'END':
            ti[0] += 1
            return
        else:
            raise Exception('after branch expected ELSE/ELSEIF/END, got %r' % (t,))

parse_stmts(True)

# Runtime overrides straight from RoPlay getPacketLength() — these win over
# the length_list tables on the wire.
OVERRIDES = {
    0x1cd: 0x1e, 0xafb: -1, 0xba1: 3, 0xba2: 0xa, 0xba3: 0xa, 0xbb5: 0xa,
    0x8d8: 0x1b, 0x8d9: 0x1e, 0x8db: 0x1b, 0x8df: 0x32, 0xaf5: 8, 0xaf6: 4,
    0x524f: 6, 0xaf9: 8, 0xbf6: -1, 0xb8f: 6, 0xb90: 2, 0xb91: 8, 0xb92: 5,
    0xae6: 0xa, 0xae7: 0x26, 0xaf8: 0xb, 0xafa: 0x3a,
    # SG$ Gepard challenge — defined outside packets2022_len_main, measured 36
    0x4753: 36,
}
table.update(OVERRIDES)

lines = ['%04X %d' % (k, table[k]) for k in sorted(table)]
open(r'D:\OpenKore\tables\dustin_recvpackets.txt', 'w', newline='\n').write('\n'.join(lines) + '\n')

print('entries:', len(table))
must = [0x64, 0x65, 0x66, 0x6b, 0x71, 0x92, 0xac4, 0xac5, 0x9fd, 0x4753, 0xaf6, 0x82d, 0x1d7, 0x1c3, 0x7f, 0x9a]
for k in must:
    print('%04x' % k, table.get(k, 'MISSING'))
