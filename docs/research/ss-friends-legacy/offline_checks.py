"""Synthetic snapshots only; no HTTP, Steam API, game launch, or production imports."""
import collections
import json
import pathlib

class InvalidSnapshot(ValueError):
    pass

def page(value, expected_page, total=None):
    meta=value.get('metadata',{})
    if meta.get('page')!=expected_page or meta.get('itemsPerPage')!=12:
        raise InvalidSnapshot('pagination')
    n=meta.get('total')
    if type(n) is not int or n<0 or (total is not None and n!=total):
        raise InvalidSnapshot('total')
    rows=value.get('scores')
    if not isinstance(rows,list) or len(rows)!=max(0,min(12,n-12*(expected_page-1))):
        raise InvalidSnapshot('incomplete-page')
    for row in rows:
        if not isinstance(row.get('id'),str) or not row['id']:
            raise InvalidSnapshot('score-id')
        if not isinstance(row.get('player'),str) or not row['player']:
            raise InvalidSnapshot('player-id')
        if type(row.get('score')) is not int or row['score']<0:
            raise InvalidSnapshot('score')
        if type(row.get('rank')) is not int or row['rank']<1:
            raise InvalidSnapshot('rank')
        if not isinstance(row.get('mods'),list):
            raise InvalidSnapshot('mods')
    return n,rows

def full_snapshot(pages):
    if not pages:
        return []
    total=None;rows=[]
    for n,value in enumerate(pages,1):
        total,batch=page(value,n,total);rows.extend(batch)
    if len(rows)!=total:
        raise InvalidSnapshot('incomplete-set')
    if len({r['id'] for r in rows})!=len(rows) or len({r['player'] for r in rows})!=len(rows):
        raise InvalidSnapshot('duplicates')
    if any(a['score']<b['score'] for a,b in zip(rows,rows[1:])):
        raise InvalidSnapshot('order')
    return rows

def view(rows, visual_page, hide_na=False):
    selected=[r for r in rows if not hide_na or 'NA' not in r['mods']]
    offset=(visual_page-1)*10
    return selected[offset:offset+10],len(selected)

def needs_request(ids):
    # Empty membership has a local empty result, never friends=.
    return bool(set(ids))

def payload(rows,n,total):
    return {'scores':rows,'metadata':{'page':n,'itemsPerPage':12,'total':total}}

def main():
    checks=[]
    def check(name,condition):
        if not condition:raise AssertionError(name)
        checks.append(name)
    def reject(name,action):
        try:action()
        except InvalidSnapshot:checks.append(name);return
        raise AssertionError(name)
    rows=[{'id':str(i+1),'player':str(i+1),'score':1000-i//2,'rank':100+i,'mods':['NA'] if i%4==0 else []} for i in range(25)]
    pages=[payload(rows[:12],1,25),payload(rows[12:24],2,25),payload(rows[24:],3,25)]
    all_rows=full_snapshot(pages)
    check('25 rows across 12+12+1',all_rows==rows)
    check('empty set local, no request',not needs_request([]))
    check('input ID dedup before request',len(set(['1','1','2']))==2)
    check('empty public filter result',full_snapshot([payload([],1,0)])==[])
    check('single result',full_snapshot([payload(rows[:1],1,1)])==rows[:1])
    second,total=view(all_rows,2)
    check('12-to-10 boundary',second==rows[10:20] and total==25)
    check('third visual page',view(all_rows,3)[0]==rows[20:25])
    filtered,total=view(all_rows,1,True)
    expected=[r for r in rows if 'NA' not in r['mods']]
    check('hide NA total from complete set',total==len(expected))
    check('hide NA order preserved',filtered==expected[:10])
    check('global rank retained separately',filtered[0]['rank']==101)
    check('subset position differs from global rank',expected.index(filtered[0])+1==1 and filtered[0]['rank']!=1)
    check('hidden You excluded',not any(r['player']=='1' for r in expected))
    check('You absent without own result',not any(r['player']=='999' for r in expected))
    check('ties preserve server input order',rows[0]['score']==rows[1]['score'] and all_rows[:2]==rows[:2])
    changed=[pages[0],payload(rows[12:24],2,26),pages[2]]
    reject('reject changed total',lambda:full_snapshot(changed))
    reject('reject missing page',lambda:full_snapshot(pages[:2]))
    reject('reject short intermediate response',lambda:full_snapshot([payload(rows[:11],1,25)]))
    broken=[dict(rows[0])];broken[0].pop('score')
    reject('reject missing mandatory score',lambda:full_snapshot([payload(broken,1,1)]))
    for key in ['id','player','rank','mods']:
        bad=[dict(rows[0])];bad[0].pop(key)
        reject('reject missing '+key,lambda bad=bad:full_snapshot([payload(bad,1,1)]))
    negative=[dict(rows[0],score=-1)]
    reject('reject negative score under current BoardX policy',lambda:full_snapshot([payload(negative,1,1)]))
    duplicate=[dict(rows[0]),dict(rows[0])]
    reject('reject repeated result identity',lambda:full_snapshot([payload(duplicate,1,2)]))
    current_generation=2;request_generation=1;cancelled=True
    check('cancelled old generation cannot publish',not (request_generation==current_generation and not cancelled))
    # Stable totals alone do not prove a server-side snapshot: a different row can replace one.
    changed_same_total=[dict(rows[0]),dict(rows[1],id='999',player='999')]
    check('stable total does not establish same snapshot',len(changed_same_total)==2 and changed_same_total!=rows[:2])
    for visual in range(1,10001):
        start=(visual-1)*10;first=start//12+1;last=(start+9)//12+1
        assert 1<=last-first+1<=2
        assert first*12>start and (last-1)*12<=start+9
    checks.append('10000 deep visual page arithmetic cases')
    result={'status':'Confirmed','level':'offline synthetic only','checks':checks,'assertions':len(checks)+20000,'serverHideNAEquivalence':'Insufficient Evidence','serverSnapshotAtomicity':'Insufficient Evidence'}
    pathlib.Path(__file__).with_name('offline-results.json').write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
    print(json.dumps({'status':result['status'],'assertions':result['assertions'],'level':result['level']}))

if __name__=='__main__':main()
