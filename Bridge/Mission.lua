-- SkyDirector v1. Runs in DCS's mission sandbox, without filesystem or sockets.
local library, seen, protected, ids, objects, created, roe, routes = {}, {}, {}, {}, {}, {}, {}, {}
local serial, counter = 0, 0
local function clean(s)
    local value=tostring(s or ""):gsub("[%c]"," ")
    return value
end
local function row(...)
    local t={...}
    for i=1,#t do t[i]=clean(t[i]) end
    return table.concat(t,"\t")
end
local capacities={}
-- Only cosmetic display smoke already present at this exact mission station.
local display={
    ["{INV-SMOKE-BLUE}"]="蓝色表演烟",["{INV-SMOKE-ORANGE}"]="橙色表演烟",
    ["{INV-SMOKE-WHITE}"]="白色表演烟",["{INV-SMOKE-RED}"]="红色表演烟",
    ["{INV-SMOKE-GREEN}"]="绿色表演烟",["{INV-SMOKE-YELLOW}"]="黄色表演烟"
}
local function station(t,i)
    local p=((t.data.payload or {}).pylons or {})[i]
    if p==nil or (type(p)=="table" and (p.CLSID=="" or p.CLSID=="<CLEAN>")) then return "" end
    return type(p)=="table" and display[p.CLSID] or false
end
local function capacity(model)
    if capacities[model]==nil then
        local ok,d=pcall(Unit.getDescByName,model)
        capacities[model]=(ok and type(d)=="table" and tonumber(d.fuelMassMax)) or 0
    end
    return math.floor(capacities[model]+.5)
end
local function copy(value)
    if type(value)~="table" then return value end
    local result={}
    for k,v in pairs(value) do result[k]=copy(v) end
    return result
end
local function template(side,kind,country,unit,group)
    local key=side..kind..unit.type
    if seen[key] and (kind=="ground" or not group) then return end
    seen[key]=true
    local t={side=side,kind=kind,cid=country,data=unit}
    if kind~="ground" then
        t.label=group and (group.name..(#group.units>1 and (" / "..unit.name) or "")) or "内置标准"
        t.role=group and group.task or "Nothing"
        t.fuel=math.floor((tonumber((unit.payload or {}).fuel) or 0)+.5)
        t.max=capacity(unit.type)
        t.stores=0
        for _,p in pairs((unit.payload or {}).pylons or {}) do
            if type(p)=="table" and p.CLSID and p.CLSID~="" and p.CLSID~="<CLEAN>" then t.stores=t.stores+1 end
        end
    end
    library[#library+1]=t
end
-- Only recorded mission routes and routes explicitly issued here are available.
-- Do not synthesize a point at the moving aircraft's current position.
local initialRoutes,routeHeights={},{}
local usedCalls,links={},{{},{}}
local function recordExisting(g,kind)
    for _,u in pairs(g.units or {}) do
        local c=u.callsign
        if c then usedCalls[tostring(type(c)=="table" and c.name or c)]=true end
    end
    for _,pt in ipairs((g.route or {}).points or {}) do
        for _,task in ipairs(((pt.task or {}).params or {}).tasks or {}) do
            local cmd=(task.params or {}).action
            if cmd and cmd.id=="EPLRS" and cmd.params and cmd.params.groupId then
                links[(kind=="ground" or kind=="ship") and 2 or 1][cmd.params.groupId]=true
            end
        end
    end
end
-- Optional final U column. Older desktops still receive the original list
-- of horizontal coordinates in its original column. A missing altitude is
-- intentionally distinct from a runway point whose altitude is zero.
local function heightField(p)
    if type(p.alt)~="number" then return "-" end
    return (p.alt_type=="RADIO" and "R" or "M")..string.format("%.2f",p.alt)
end
local function heightsOf(points)
    local z={}
    for _,p in ipairs(points or {}) do
        if type(p.x)=="number" and type(p.y)=="number" then z[#z+1]=heightField(p) end
    end
    return #z>0 and table.concat(z,",") or "-"
end
local function routeCoordinates(points)
    local coords={}
    for _,p in ipairs(points or {}) do
        if type(p.x)=="number" and type(p.y)=="number" then
            local lat,lon=coord.LOtoLL({x=p.x,y=0,z=p.y})
            coords[#coords+1]=string.format("%.7f,%.7f",lat,lon)
        end
    end
    if #coords>0 then return table.concat(coords,",") end
end
local missionStatics={}
for _,s in ipairs({"red","blue","neutrals"}) do
    local side=s=="neutrals" and "neutral" or s
    for _,country in pairs((env.mission.coalition[s] or {}).country or {}) do
        for _,g in pairs((country.static or {}).group or {}) do
            for _,u in pairs(g.units or {}) do
                if u.name then missionStatics[u.name]={side=side,model=u.type} end
            end
        end
        for cat,kind in pairs({vehicle="ground",plane="air",helicopter="helo",ship="ship"}) do
            for _,g in pairs((country[cat] or {}).group or {}) do
                recordExisting(g,kind)
                if g.groupId then initialRoutes[g.groupId]=(g.route or {}).points end
                for _,u in pairs(g.units or {}) do
                    if u.skill=="Client" or u.skill=="Player" then protected[g.name]=true end
                end
                if kind~="ship" and not protected[g.name] and side~="neutral" then
                    for _,u in pairs(g.units or {}) do
                        if u.type then template(side,kind,country.id,u,g) end
                    end
                end
            end
        end
    end
    local first=(env.mission.coalition[s] or {}).country or {}
    local _,c=next(first)
    if c and side~="neutral" then
        template(side,"ground",c.id,{type="IKARUS Bus"})
        template(side,"air",c.id,{type="Yak-40",payload={fuel=3000,pylons={}}})
    end
end

local categories={[0]="air",[1]="helo",[2]="ground",[3]="ship"}
local sides={[0]="neutral",[1]="red",[2]="blue"}
local laserGroups={}
local function inspect(g)
    if not g or not g:isExist() then return end
    local kind=categories[g:getCategory()]
    if not kind then return end
    local name=g:getName()
    if laserGroups[name]==g:getID() then return end
    local reason=protected[name] and "玩家席位" or ""
    local members={}
    for _,u in pairs(g:getUnits() or {}) do
        if u:isExist() and u:isActive() and u:getLife()>0 then
            local player=u:getPlayerName()
            members[#members+1]={unit=u,player=player and player~="" and 1 or 0,playerName=player or ""}
            if player and player~="" then reason="玩家控制" end
        end
    end
    if #members==0 then return end
    local signature=tostring(g:getID())..":"..name
    local id=ids[signature]
    if not id then
        serial=serial+1
        id=serial
        ids[signature]=id
        objects[id]={name=name,gid=g:getID(),key=signature}
    end
    local birth=created[name]
    if birth and birth.gid~=g:getID() then created[name]=nil; birth=nil end
    if birth and timer.getTime()-birth.time<4 then reason="正在生成" end
    return {id=id,g=g,kind=kind,count=#members,name=name,unit=members[1].unit,lock=reason,members=members}
end
-- Cache only within a live unit's lifetime. A shot invalidates its entry.
local ammoCache={}
local function armament(u)
    local key=u:getID()
    local now=timer.getTime()
    local cached=ammoCache[key]
    if cached and cached.untilTime>now then return cached end
    local m={untilTime=now+3+(tonumber(key) or 0)%8*.29,range=0,types={},total=0,shells=0}
    ammoCache[key]=m
    local ok,desc=pcall(u.getDesc,u)
    if ok and desc then m.range=tonumber(desc.threatRange or desc.ThreatRange) or 0 end
    local valid,ammo=pcall(u.getAmmo,u)
    if valid and type(ammo)=="table" then
        m.known=true
        for _,item in pairs(ammo) do
            local d=item.desc or {}
            if (tonumber(item.count) or 0)>0 then
                m.total=m.total+item.count
                if d.category==0 then m.shells=m.shells+item.count end
                if d.typeName then m.types[#m.types+1]=d.typeName end
                for _,field in ipairs({"rangeMaxAltMax","rangeMaxAltMin","rangeMax","maxRange"}) do
                    m.range=math.max(m.range,tonumber(d[field]) or 0)
                end
            end
        end
    end
    return m
end
local function telemetry(a,m)
    local u=m.unit
    local p=u:getPoint()
    local lat,lon=coord.LOtoLL(p)
    local v=u:getVelocity()
    local dir=u:getPosition().x
    local course=(math.deg(math.atan2(dir.z,dir.x))+360)%360
    local ratio,cap="-",0
    if a.kind=="air" or a.kind=="helo" then
        local ok,f=pcall(u.getFuel,u)
        if ok and type(f)=="number" then ratio=string.format("%.5f",f) end
        cap=capacity(u:getTypeName())
    end
    local agl="-"
    if a.kind=="helo" or a.kind=="air" then
        local ok,h=pcall(land.getHeight,{x=p.x,y=p.z})
        if ok and h then agl=string.format("%.1f",p.y-math.max(0,h)) end
    end
    local weapons=armament(u)
    if not weapons.initial then
        local good,hp=pcall(u.getLife0,u)
        weapons.initial=good and hp or "-"
        weapons.call=""
        if a.kind=="air" or a.kind=="helo" then
            local ok,c=pcall(u.getCallsign,u)
            if ok then weapons.call=c or "" end
        end
        weapons.ammoTypes=table.concat(weapons.types,",")
    end
    local life=u:getLife()
    return row("V",a.id,u:getID(),u:getName(),u:getTypeName(),m.player,
        string.format("%.7f",lat),string.format("%.7f",lon),string.format("%.2f",p.y),
        string.format("%.3f",math.sqrt(v.x*v.x+v.z*v.z)*3.6),math.floor(course+.5)%360,
        math.ceil(life),ratio,cap,agl,math.floor(weapons.range),weapons.known and weapons.total or "-",weapons.ammoTypes,weapons.initial,weapons.call,string.format("%.3f",life),m.playerName)
end
local function describe(g,alive)
    local a=inspect(g)
    if not a then return end
    local uid,life=a.unit:getID(),a.unit:getLife()
    local birth=created[a.name]
    if not routes[a.id] then
        routes[a.id]=(birth and birth.path) or routeCoordinates(initialRoutes[g:getID()]) or "-"
        if a.kind=="air" or a.kind=="helo" then
            routeHeights[a.id]=(birth and birth.levels) or heightsOf(initialRoutes[g:getID()])
        end
    end
    alive[a.id]=true
    local p=a.unit:getPoint()
    local lat,lon=coord.LOtoLL(p)
    local v=a.unit:getVelocity()
    local dir=a.unit:getPosition().x
    local heading=(math.deg(math.atan2(dir.z,dir.x))+360)%360
    local line=row("U",a.id,a.name,a.kind,sides[g:getCoalition()],a.unit:getTypeName(),a.count,
        string.format("%.6f",lat),string.format("%.6f",lon),math.floor(p.y+.5),
        math.floor(math.sqrt(v.x*v.x+v.z*v.z)*3.6+.5),math.floor(heading+.5),
        a.lock,roe[a.id] or "unknown",routes[a.id] or "-",birth and 1 or 0,
        g:getID(),uid,math.ceil(life),routeHeights[a.id] or "-")
    if a.kind=="air" or a.kind=="helo" then
        local ok,f=pcall(a.unit.getFuel,a.unit)
        local ratio=ok and type(f)=="number" and string.format("%.5f",f) or "-"
        line=line.."\n"..row("F",a.id,ratio,capacity(a.unit:getTypeName()),
            birth and birth.label or "-",birth and birth.role or "-",birth and birth.fuel or 0)
    end
    local rows={line}
    for _,m in ipairs(a.members) do rows[#rows+1]=telemetry(a,m) end
    return table.concat(rows,"\n")
end
local refs={}
for _,side in ipairs({"blue","red"}) do
    local p=(env.mission.coalition[side] or {}).bullseye
    if p and type(p.x)=="number" and type(p.y)=="number" then
        local ok,lat,lon=pcall(coord.LOtoLL,{x=p.x,y=0,z=p.y})
        if ok and lat and lon then
            if #refs==0 then refs[1]=row("C",lat,lon) end
            refs[#refs+1]=row("BULL",side,lat,lon)
        end
    end
end
local home=table.concat(refs,"\n")
-- DCS mission statics have no Group controller. Keep their identities separate
-- even when a static and a player slot share a numeric mission ID.
local statics,lasers={},{}
local function collectStatics(rows)
    local found,byName={},{}
    local function add(o,side)
        if not o or not o:isExist() then return end
        local name=o:getName()
        if not name or byName[name] then return end
        local life=o:getLife()
        if life and life<=0 then return end
        local raw=o:getID()
        if not raw then return end
        local uid="s"..tostring(raw)
        if found[uid] then return end
        local item=statics[uid]
        if not item or item.name~=name then
            serial=serial+1
            item={name=name,id="s"..serial}
        end
        local p=o:getPoint()
        -- Buildings are stationary. Reuse their encoded rows until damaged or moved.
        if item.line and item.x==p.x and item.y==p.y and item.z==p.z and item.life==life and item.side==side then
            item.object=o
            found[uid],byName[name]=item,true
            rows[#rows+1]=item.line
            return
        end
        local lat,lon=coord.LOtoLL(p)
        local meta=missionStatics[name]
        local model=o:getTypeName() or (meta and meta.model) or "Static"
        local hp=life or 0
        local id=item.id
        local line=row("U",id,name,"static",side,model,1,lat,lon,p.y,0,0,"任务静态物体","unknown","-",0,uid,uid,hp,"-")
        item.x,item.y,item.z,item.life,item.side=p.x,p.y,p.z,life,side
        item.line=line.."\n"..row("V",id,uid,name,model,0,lat,lon,p.y,0,0,hp,"-",0,"-",0,"-","","-","",hp,"")
        rows[#rows+1]=item.line
        item.object=o
        found[uid],byName[name]=item,true
    end
    if coalition.getStaticObjects then
        for side,label in pairs(sides) do
            local ok,list=pcall(coalition.getStaticObjects,side)
            if ok and type(list)=="table" then
                for _,o in pairs(list) do pcall(add,o,label) end
            end
        end
    end
    -- Some mission objects are only addressable by the editor unit name.
    if StaticObject and StaticObject.getByName then
        for name,meta in pairs(missionStatics) do
            if not byName[name] then
                local ok,o=pcall(StaticObject.getByName,name)
                if ok then pcall(add,o,meta.side) end
            end
        end
    end
    statics=found
end
local frame=0
local cachedTemplates
local function snapshot()
    local rows={row("H",env.mission.theatre or "DCS",math.floor(timer.getTime()))}
    frame=frame+1
    if frame%60==0 then
        for id,m in pairs(ammoCache) do if m.untilTime<timer.getTime() then ammoCache[id]=nil end end
    end
    rows[#rows+1]=row("Q",frame,string.format("%.3f",timer.getTime()))
    if home then rows[#rows+1]=home end
    local alive={}
    for _,side in ipairs({2,1,0}) do
        local listed={}
        for _,g in pairs(coalition.getGroups(side) or {}) do
            local ok,line=pcall(describe,g,alive)
            if not ok then error("incomplete group snapshot: "..tostring(line)) end
            if line then
                rows[#rows+1]=line
                listed[g:getID()]=true
            end
        end
        -- Player-created flights may appear in getPlayers before getGroups.
        if coalition.getPlayers then
            local ok,pilots=pcall(coalition.getPlayers,side)
            if ok and type(pilots)=="table" then
                for _,u in pairs(pilots) do
                    pcall(function()
                        local g=u:getGroup()
                        if g and not listed[g:getID()] then
                            local line=describe(g,alive)
                            if line then rows[#rows+1]=line;listed[g:getID()]=true end
                        end
                    end)
                end
            end
        end
    end
    collectStatics(rows)
    rows[#rows+1]=row("TOOLS","director1","director2","placement2","laser3")
    for code,l in pairs(lasers) do
        local state=l.stopping and "stopping" or l.state or "pending"
        if state=="tracked" and l.obstructed then state="blocked" end
        local sample=l.sample
        if l.updated and timer.getTime()-l.updated>1 then state,sample="stale",nil end
        local lat,lon,alt="-","-","-"
        if sample then
            local ok,y,x=pcall(coord.LOtoLL,sample)
            if ok and y and x then lat,lon,alt=y,x,sample.y else state="unverified" end
        end
        rows[#rows+1]=row("LASER",code,l.token,l.target,l.lat or "-",l.lon or "-",state,lat,lon,alt)
    end
    for id,obj in pairs(objects) do
        if not alive[id] then
            local born=created[obj.name]
            if born and born.gid==obj.gid and not Group.getByName(obj.name) then
                for _,name in ipairs(born.calls or {}) do usedCalls[name]=nil end
                if born.linkPool and born.config.linkId then links[born.linkPool][born.config.linkId]=nil end
                created[obj.name]=nil
            end
            ids[obj.key],objects[id],routes[id],roe[id]=nil,nil,nil,nil
            routeHeights[id]=nil
        end
    end
    if cachedTemplates then
        rows[#rows+1]=cachedTemplates
        return table.concat(rows,"\n")
    end
    local first=#rows+1
    for i,t in ipairs(library) do
        rows[#rows+1]=row("T",i,t.side,t.kind,t.data.type)
        if t.kind~="ground" then
            rows[#rows+1]=row("P",i,t.label,t.role,t.fuel,t.max,t.stores)
            for slot in pairs((t.data.payload or {}).pylons or {}) do
                if type(slot)=="number" and slot>=1 and slot<=64 then
                    local label=station(t,slot)
                    if label~="" then rows[#rows+1]=row("D",i,slot,label or "-") end
                end
            end
        end
    end
    cachedTemplates=table.concat(rows,"\n",first)
    return table.concat(rows,"\n")
end

local function number(v,min,max)
    local n=tonumber(v)
    if not n or n~=n or n<min or n>max then error("范围无效",0) end
    return n
end
local function location(lat,lon)
    local pt=coord.LLtoLO(number(lat,-85,85),number(lon,-180,180),0)
    local flat={x=pt.x,y=pt.z}
    pt.y=math.max(0,land.getHeight(flat))
    return pt
end
local function waypoint(p,kind,speed,alt,initial,agl)
    local ground=kind=="ground"
    if ground then
        local water=land.getSurfaceType({x=p.x,y=p.z})
        if water==2 or water==3 then error("请把地面单位或途经点放在陆地上",0) end
    elseif not initial and not agl and alt<p.y+(kind=="helo" and 30 or 100) then
        error(kind=="helo" and "直升机离地不足 30 米，请调整海拔或选择离地高度" or "离地不足 100 米",0)
    end
    local wp={x=p.x,y=p.z,type="Turning Point",action=ground and "Off Road" or "Turning Point",
        speed=speed/3.6,speed_locked=true,ETA_locked=false,
        task={id="ComboTask",params={tasks={}}}}
    if not ground then
        -- AI can treat a new RADIO route as MSL on the dedicated server.
        -- Resolve the surface at each selected point, then pass an explicit MSL altitude.
        wp.alt=initial and p.y or (agl and p.y+alt or alt)
        wp.alt_type="BARO"
    end
    return wp
end
local function aircraftConfig(t,code)
    local clean,fuel,role,edits=0,0,0,""
    if code~="-" then
        local a,b,c,tail=code:match("^ac%.([01])%.(%d+)%.(%-?%d+)(.*)$")
        if not a then error("飞机配置格式无效",0) end
        clean,fuel,role=tonumber(a),tonumber(b),tonumber(c)
        edits=tail
    end
    local task="Nothing"
    if role~=0 and role~=-1 then
        local r=library[role]
        if not r or r.kind~=t.kind or r.side~=t.side or r.data.type~=t.data.type then
            error("任务类别与机型不一致",0)
        end
        task=r.role
    end
    local cap=t.max>0 and t.max or t.fuel
    if fuel>cap then error("超出可用内油范围",0) end
    local payload=copy(t.data.payload or {})
    if clean==1 then payload.pylons={}; payload.name=nil; payload.payloadId=nil end
    if fuel>0 then payload.fuel=fuel end
    local label=clean==1 and "无外挂" or t.label
    local used={}
    while edits~="" do
        local ix,id,rest=edits:match("^%.s(%d+)x(%d+)(.*)$")
        ix,id=tonumber(ix),tonumber(id)
        if not ix or ix<1 or ix>64 or used[ix] or (clean==0 and not station(t,ix)) then error("此挂点不可编辑",0) end
        edits,used[ix]=rest,true
        payload.pylons=payload.pylons or {}
        payload.name,payload.payloadId=nil,nil
        if id==0 then
            payload.pylons[ix]=nil
        else
            local other=library[id]
            if not other or other.kind~=t.kind or other.side~=t.side or other.data.type~=t.data.type
                or not station(other,ix) or station(other,ix)=="" then error("表演烟预设不匹配",0) end
            payload.pylons[ix]={CLSID=other.data.payload.pylons[ix].CLSID}
        end
        label=label.." · "..ix.." "..(id==0 and "空" or station(library[id],ix))
    end
    return payload,task,role==-1,label
end
local function spawn(t,p,speed,alt,code,agl)
    local ground=t.kind=="ground"
    local wp=waypoint(p,t.kind,speed,alt,false,agl)
    local n
    repeat
        counter=counter+1
        n="SD-"..tostring(math.floor(timer.getTime())).."-"..counter
    until not Group.getByName(n) and not Unit.getByName(n.."-1") and not protected[n]
    local u={name=n.."-1",type=t.data.type,skill="Average",x=p.x,y=p.z,heading=0,playerCanDrive=false}
    local pts={wp}
    local task,orbit,label="Ground Nothing",false,nil
    if not ground then
        u.alt,u.alt_type,u.speed,u.psi=agl and (p.y+alt) or alt,"BARO",speed/3.6,0
        u.payload,task,orbit,label=aircraftConfig(t,code)
        u.callsign=copy(t.data.callsign)
        u.onboard_num=string.format("%03d",counter%1000)
        local ahead=orbit and (t.kind=="helo" and 500 or 1800) or (t.kind=="helo" and 2500 or 8000)
        local dest={x=p.x+ahead,z=p.z,y=math.max(0,land.getHeight({x=p.x+ahead,y=p.z}))}
        pts[2]=waypoint(dest,t.kind,speed,alt,false,agl)
        if orbit then
            pts[2].task.params.tasks[1]={id="Orbit",number=1,enabled=true,auto=false,
                params={pattern="Circle",point={x=dest.x,y=dest.z},speed=speed/3.6,altitude=agl and dest.y+alt or alt}}
        end
    end
    local data={name=n,x=p.x,y=p.z,visible=true,hidden=false,hiddenOnPlanner=false,hiddenOnMFD=false,
        lateActivation=false,uncontrolled=false,
        start_time=0,task=task,tasks={},route={points=pts},units={u}}
    local g=coalition.addGroup(t.cid,({ground=2,air=0,helo=1})[t.kind],data)
    if not g then error("DCS 未创建该编组",0) end
    created[n]={time=timer.getTime(),gid=g:getID(),unit=u.name,path=routeCoordinates(pts),levels=heightsOf(pts),label=label,
        role=orbit and "Orbit" or task,fuel=math.floor((tonumber((u.payload or {}).fuel) or 0)+.5)}
    if not ground and env.info then
        env.info("SkyDirector AIR "..n.." fuelKg="..created[n].fuel.." role="..clean(created[n].role).." preset="..clean(label))
    end
    return n
end
-- v2. Stable mission-local identifiers are checked again when a queued
-- order runs. A respawn with the same name must not inherit an old order.
local plans={}
local planOwner={}
local formations={off="Off Road",road="On Road",rank="Rank",diamond="Diamond",cone="Cone"}
local function countrySide(cid)
    if coalition.getCountryCoalition then
        local ok,s=pcall(coalition.getCountryCoalition,cid)
        if ok and sides[s] then return s end
    end
    for _,key in ipairs({"red","blue","neutrals"}) do
        local s=key=="red" and 1 or (key=="blue" and 2 or 0)
        for _,id in pairs((env.mission.coalitions or {})[key] or {}) do if id==cid then return s end end
        for _,c in pairs((env.mission.coalition[key] or {}).country or {}) do if c.id==cid then return s end end
    end
    return 0
end
local function countries(ids)
    local result={}
    for id in ids:gmatch("%d+") do result[#result+1]=row("B",id,sides[countrySide(tonumber(id))]) end
    return table.concat(result,"\n")
end
local function unhex(s)
    if not s or #s==0 or #s%2~=0 or #s>1024 or s:find("[^%x]") then error("目录项无效",0) end
    return (s:gsub("..",function(b)return string.char(tonumber(b,16)) end))
end
local function lookup(id,gid)
    local known=objects[tonumber(id)]
    if not known or tonumber(known.gid)~=tonumber(gid) then return end
    local obj=Group.getByName(known.name)
    if not obj or not obj:isExist() or obj:getID()~=known.gid then return end
    return obj
end
local function resolveTarget(token)
    local id,gid,uid=token:match("^u(%d+)x(%d+)x(%d+)$")
    if not id then id,gid=token:match("^g(%d+)x(%d+)$") end
    local g=id and lookup(id,gid)
    if not g then return end
    -- DCS may return a string for Unit:getID(), even when Group:getID() is numeric.
    -- Keep the original group identity check and normalize only the comparison.
    for _,u in ipairs(g:getUnits() or {}) do
        if (not uid or tonumber(u:getID())==tonumber(uid)) and u:isExist() and u:isActive() and u:getLife()>0 then
            return g,u,uid and tonumber(uid)
        end
    end
end
local function targetList(text,side,blast)
    local result,unique={},{}
    if not text or text=="-" then return result end
    for token in text:gmatch("[^.]+") do
        local g,u,uid=resolveTarget(token)
        if not g then error("第 "..(#result+1).." 个目标已离场或已失活，请重新选择",0) end
        if blast and not uid then error("请指定具体单位",0) end
        if not blast and (side==0 or g:getCoalition()==side or g:getCoalition()==0) then error("仅能指定敌对阵营目标",0) end
        if unique[token] or #result>=50 then error("目标重复或超过 50 个",0) end
        result[#result+1]=blast and u:getPoint() or token
        unique[token]=true
    end
    return result
end
local function blastList(text)
    -- Resolve every current position exactly once before modifying the world.
    local points=targetList(text,nil,true)
    if #points<1 then error("请添加爆炸目标",0) end
    for _,p in ipairs(points) do trigger.action.explosion(p,1500) end
    return "已触发 "..#points.." 处爆炸 · 威力 1500"
end
local function surfacePoint(p,kind,mode)
    local xy={x=p.x,y=p.z}
    local water=land.getSurfaceType(xy)
    if kind=="ship" and water~=3 then error("舰船请放在深水区",0) end
    if kind=="ground" then
        if water==2 or water==3 then error("地面载具请放在陆地",0) end
        if not formations[mode] then error("地面队形无效",0) end
    end
end
local function movePoint(p,kind,speed,mode)
    local wp={x=p.x,y=p.z,type="Turning Point",action=kind=="ground" and formations[mode] or "Turning Point",
        speed=speed/3.6,speed_locked=true,ETA_locked=false,task={id="ComboTask",params={tasks={}}}}
    if kind=="ship" then wp.alt=0;wp.alt_type="BARO" end
    return wp
end
local function engageRules(g,kind,designated)
    local opt=kind=="ship" and AI.Option.Naval or kind=="ground" and AI.Option.Ground or AI.Option.Air
    if not opt then opt=AI.Option.Ground end
    local values=opt.val.ROE
    local free=values.WEAPON_FREE or values.OPEN_FIRE_WEAPON_FREE or values.OPEN_FIRE
    local ctl=g:getController()
    if kind=="ground" or kind=="ship" then
        if ctl.setOnOff then ctl:setOnOff(true) end
        if opt.id.ALARM_STATE and opt.val.ALARM_STATE and opt.val.ALARM_STATE.RED then
            ctl:setOption(opt.id.ALARM_STATE,opt.val.ALARM_STATE.RED)
        end
    end
    if opt==AI.Option.Air then
        if opt.id.RADAR_USING then ctl:setOption(opt.id.RADAR_USING,3) end
        if opt.id.RESTRICT_TARGET then ctl:setOption(opt.id.RESTRICT_TARGET,0) end
    end
    ctl:setOption(opt.id.ROE,designated and values.OPEN_FIRE or free)
    roe[ids[tostring(g:getID())..":"..g:getName()] or 0]="open"
end
local roles={cap={"Air"},cas={"Helicopters","Ground Units","Light armed ships"},sead={"Air Defence"},antiship={"Ships"}}
local function autoTask(role)
    return {id="EngageTargets",params={targetTypes=roles[role] or {"Air","Ground Units","Ships"},priority=0,maxDistEnabled=false}}
end
local function validSpeed(kind,n)
    local v=({air={120,2200},helo={30,450},ground={0,160},ship={0,120}})[kind]
    return number(n,v[1],v[2])
end
local function planFor(kind,role,mode,speed,targets,side)
    if roles[role] and kind~="air" and kind~="helo" then error("仅限航空单位",0) end
    if (role=="intercept" or role=="airhold") and kind~="ground" and kind~="ship" then error("仅限地面或舰船",0) end
    if not roles[role] and not ({auto=true,target=true,idle=true,orbit=true,intercept=true,airhold=true})[role] then error("未知任务",0) end
    if kind=="ground" and not formations[mode] then error("机动方式无效",0) end
    if role=="orbit" and kind~="air" and kind~="helo" then error("仅飞行器支持盘旋",0) end
    local queue=role=="target" and targetList(targets,side,false) or {}
    if role=="target" and #queue==0 then error("请先添加敌对目标",0) end
    return {kind=kind,role=role,mode=mode,speed=validSpeed(kind,speed),queue=queue,index=1,next=0}
end
local function ammoStatus(g)
    local total,shells=0,0
    for _,u in ipairs(g:getUnits()) do
        local m=armament(u)
        if not m.known then return "" end
        total=total+m.total
        shells=shells+m.shells
    end
    if total==0 then return "无可用弹药" end
    return shells==total and "仅有机炮" or ""
end
local function intercept(g,a,objective,p)
    local lead=g:getUnits()[1]
    local pos=lead:getPoint()
    local dir=lead:getPosition().x
    local speed=math.max(a.speed, a.kind=="helo" and 45 or 250)
    local start=waypoint(pos,a.kind,speed,pos.y,true)
    local dest=p or {x=pos.x+dir.x*15000,z=pos.z+dir.z*15000}
    local height=math.max(pos.y,land.getHeight({x=dest.x,y=dest.z})+200)
    local finish=waypoint({x=dest.x,z=dest.z,y=height},a.kind,speed,height,true)
    objective.enabled,objective.auto,objective.number=true,false,1
    start.task.params.tasks={objective}
    finish.task.params.tasks={{id="Orbit",number=1,enabled=true,auto=false,
        params={pattern="Circle",point={x=dest.x,y=dest.z},speed=speed/3.6,altitude=height}}}
    return {id="Mission",params={route={points={start,finish}}}}
end
local function identify(g,target,uid)
    for _,own in ipairs(g:getUnits()) do
        if own.getController then
            local ctl=own:getController()
            if ctl and ctl.knowTarget then
                for _,u in ipairs(target:getUnits()) do
                    if not uid or tonumber(u:getID())==uid then pcall(ctl.knowTarget,ctl,u,true,true) end
                end
            end
        end
    end
end
local function tickPlan(g,a,t)
    local ctl=g:getController()
    local flying=a.kind=="air" or a.kind=="helo"
    if a.role=="intercept" or a.role=="airhold" then
        local opt=a.kind=="ship" and AI.Option.Naval or AI.Option.Ground
        local enable=a.role=="intercept"
        if enable then engageRules(g,a.kind,false) end
        ctl:setOption(opt.id.ENGAGE_AIR_WEAPONS or 20,enable)
        a.state=enable and "已允许拦截来袭武器" or "已关闭武器拦截"
        a.next=math.huge
        return
    end
    if a.role~="target" and a.role~="auto" and not roles[a.role] then
        a.state=a.state=="等待 AI" and "已下达" or a.state
        a.next=math.huge
        return
    end
    local first=not a.started
    if first then ctl:resetTask() end
    if first or not ctl:hasTask() then engageRules(g,a.kind,a.role=="target" and flying) end
    a.next=t+3
    local ammo=flying and ammoStatus(g) or ""
    if a.role=="auto" or roles[a.role] then
        if flying and (first or not ctl:hasTask()) then ctl:setTask(intercept(g,a,autoTask(a.role))) end
        a.started=true
        a.state=ammo=="无可用弹药" and ammo or "自主搜索"..(ammo~="" and " · "..ammo or "")
        return
    end
    while a.index<=#a.queue do
        local target,u,uid=resolveTarget(a.queue[a.index])
        if not target or target:getCoalition()==g:getCoalition() or target:getCoalition()==0 then
            if a.active then ctl:resetTask() end
            a.index=a.index+1
            a.active,a.shot=nil,nil
        else
            local p=u:getPoint()
            local me=g:getUnits()[1]
            if not me then return end
            local pos=me:getPoint()
            if flying then
                -- hasTask is not a task identifier. Recover dropped tasks now,
                -- or a possible external takeover after prolonged lack of progress.
                identify(g,target,uid)
                local distance=math.sqrt((p.x-pos.x)^2+(p.z-pos.z)^2)
                if a.active~=a.index or not ctl:hasTask() or
                    (t-(a.progress or 0)>90 and t-(a.shot or 0)>90) then
                    local task=uid and {id="AttackUnit",params={unitId=uid,groupAttack=true,attackQtyLimit=false}} or
                        {id="AttackGroup",params={groupId=target:getID(),groupAttack=true,attackQtyLimit=false}}
                    if target:getCategory()<2 then
                        task.id=uid and "EngageUnit" or "EngageGroup"
                        task.params.priority=0
                    end
                    ctl:setTask(intercept(g,a,task,p))
                    a.progress,a.best=t,distance
                    a.issued=(a.issued or 0)+1
                elseif distance<a.best-500 then
                    a.progress,a.best=t,distance
                end
                a.state=ammo=="无可用弹药" and ammo or "指定攻击"..(ammo~="" and " · "..ammo or "")
            else
                -- Ground and naval controllers do not implement AttackUnit.
                -- Re-evaluate the live target instead of leaving a stale point.
                local dx,dz=p.x-pos.x,p.z-pos.z
                local distance=math.sqrt(dx*dx+dz*dz)
                local range=0
                for _,unit in ipairs(g:getUnits()) do
                    range=math.max(range,armament(unit).range)
                end
                if range==0 then range=a.kind=="ship" and 4000 or 900 end
                local dest={x=p.x,z=p.z}
                if distance>range*.85 and a.speed>0 then
                    local step=math.min(1,math.max(0,1-range*.65/distance))
                    local available=false
                    for i=0,12 do
                        local k=step*(1-i/13)
                        dest={x=pos.x+dx*k,z=pos.z+dz*k}
                        if pcall(surfacePoint,dest,a.kind,a.mode) then available=true;break end
                    end
                    if available then
                        local way={movePoint(pos,a.kind,a.speed,a.mode),movePoint(dest,a.kind,a.speed,a.mode)}
                        ctl:setTask({id="Mission",params={route={points=way}}})
                        a.state="接近目标"
                    else a.state="无可用途经点" end
                elseif distance>range then a.state="速度为零 · 等待进入射程"
                elseif target:getCategory()==0 or target:getCategory()==1 then a.state="等待防空交战"
                else
                    ctl:setTask({id="FireAtPoint",params={point={x=p.x,y=p.z},radius=uid and 5 or 20,expendQty=4,expendQtyEnabled=true}})
                    a.state="指示射击"
                end
            end
            a.started=true
            a.active=a.index
            a.next=t+(flying and 3 or 12)
            return
        end
    end
    a.state="目标已离场"
    a.next=math.huge
end
-- A weapon lives independently of its launcher. Never reuse its selection ID.
local flyingWeapons,weaponSerial={},0
local function launch(e)
    local w=e.weapon
    local desc=w:getDesc()
    local kind=({[1]="missile",[2]="rocket",[3]="bomb"})[desc.category]
    if not kind then return end
    local name=desc.displayName
    if not name or name=="" then name=w:getTypeName() end
    local side=e.initiator and e.initiator:getCoalition() or w:getCoalition()
    weaponSerial=weaponSerial+1
    flyingWeapons[weaponSerial]={obj=w,kind=kind,name=name,side=sides[side] or "neutral"}
end
local function weaponRow(id,item)
    local w=item.obj
    if not w:isExist() then return end
    local p,v=w:getPoint(),w:getVelocity()
    local lat,lon=coord.LOtoLL(p)
    -- Project the velocity into the same geographic axes as our map, including
    -- convergence between DCS grid north and true north.
    local y,x=coord.LOtoLL({x=p.x+v.x,y=p.y+v.y,z=p.z+v.z})
    local speed=math.sqrt(v.x*v.x+v.y*v.y+v.z*v.z)
    return row("W",id,item.kind,item.side,item.name,string.format("%.7f",lat),string.format("%.7f",lon),
        string.format("%.2f",p.y),string.format("%.3f",speed),string.format("%.7f",y),
        string.format("%.7f",x),string.format("%.2f",v.y))
end
local function weaponFrame()
    local rows={}
    for id,item in pairs(flyingWeapons) do
        local ok,line=pcall(weaponRow,id,item)
        if ok and line then rows[#rows+1]=line else flyingWeapons[id]=nil end
    end
    if #rows==0 then return "-" end
    return string.format("%.3f",timer.getTime()).."\n"..table.concat(rows,"\n")
end
local function maintain(_,t)
    if not SkyDirectorV1 or SkyDirectorV1.planOwner~=planOwner then return nil end
    -- The hook stops polling while the desktop is disconnected.
    for id,item in pairs(flyingWeapons) do
        local ok,alive=pcall(item.obj.isExist,item.obj)
        if not ok or not alive then flyingWeapons[id]=nil end
    end
    for name,a in pairs(plans) do
        local ok,why=pcall(function()
            local g=Group.getByName(name)
            if not g or not g:isExist() or g:getID()~=a.gid then plans[name]=nil;return end
            if t>=a.next then
                if protected[name] then plans[name]=nil;return end
                for _,u in pairs(g:getUnits() or {}) do
                    local player=u:getPlayerName()
                    if player and player~="" then plans[name]=nil;return end
                end
                tickPlan(g,a,t)
            end
        end)
        if not ok then
            a.next=t+10;a.state="任务错误 · "..clean(why):sub(1,120)
            if env.warning then env.warning("Director order "..name.." "..tostring(why)) end
        end
    end
    return t+1
end
timer.scheduleFunction(maintain,nil,timer.getTime()+1)
local function attach(g,a)
    a.gid=g:getID()
    a.state="等待 AI"
    a.next=timer.getTime()+1
    plans[g:getName()]=a
end
if world and world.addEventHandler and world.event then
    local watcher={}
    function watcher:onEvent(e)
        if not SkyDirectorV1 or SkyDirectorV1.planOwner~=planOwner then return end
        if e and e.id==world.event.S_EVENT_SHOT and e.weapon then pcall(launch,e) end
        if not e or not e.initiator or (e.id~=world.event.S_EVENT_SHOT and e.id~=world.event.S_EVENT_SHOOTING_START) then return end
        pcall(function()
            local u=e.initiator
            ammoCache[u:getID()]=nil
            local g=u:getGroup()
            local a=g and plans[g:getName()]
            if a and a.gid==g:getID() and (a.role=="target" or a.role=="auto" or roles[a.role]) then
                a.shot=timer.getTime()
                a.shots=(a.shots or 0)+1
            end
        end)
    end
    world.addEventHandler(watcher)
end
local function planRows()
    local rows={}
    for name,a in pairs(plans) do
        rows[#rows+1]=row("O",a.gid,a.role,a.mode,a.speed,table.concat(a.queue,"."),a.index,a.state..((a.role=="target" or a.role=="auto" or roles[a.role]) and
            (a.shots and " · 编组已开火 "..a.shots.." 次" or " · 未见开火") or ""))
    end
    return table.concat(rows,"\n")
end

local function settings(a)
    if not a[13] or a[13]:sub(1,3)~="cfg" then return {skill="High"} end
    local raw=table.remove(a,13)
    local base,call,flight,member,link,orbit=raw:match("^(cfg%..+)%.(%w+)%.(%d+)%.(%d+)%.([01])%.(%w+)$")
    local skill,hz,mod,ch,band,ident,role,has=(base or raw):match(
        "^cfg%.(%a+)%.(%d+)%.([01])%.(%d+)%.([XY])%.(%w+)%.(%a+)%.([01])$")
    if not skill or not ({Average=true,Good=true,High=true,Excellent=true,Random=true})[skill] then error("AI 等级无效",0) end
    local cfg={skill=skill,call=call,flight=tonumber(flight),member=tonumber(member),link=link=="1",orbit=orbit or "circle"}
    if role=="none" then
        if hz~="0" or ch~="0" then error("该型号不支持支援设置",0) end
        return cfg
    end
    cfg.hz=number(hz,30000000,399975000)
    cfg.mod=tonumber(mod)
    cfg.role=role
    ch=number(ch,0,126)
    if ch>0 then
        if #ident>3 or not ident:match("^[A-Z0-9]+$") then error("TACAN 识别码无效",0) end
        -- Match the installed editor's fill_TACAN for normal and A/A stations.
        local aa=role=="awacs" or role=="tanker" and has=="0"
        local y=band=="Y"
        local system=role=="carrier" and 3 or aa and (y and 14 or 13) or (y and 5 or 4)
        local base=(aa or y) and (ch<64 and 1087 or 961) or (ch<64 and 961 or 1087)
        cfg.beacon={type=4,system=system,channel=ch,modeChannel=band,AA=aa,bearing=not aa,
            callsign=ident,frequency=(base+ch)*1000000}
    end
    return cfg
end
local function orbitTask(code,p,speed,alt)
    local params={pattern="Circle",point={x=p.x,y=p.z},speed=speed/3.6,altitude=alt}
    if code and code~="circle" then
        local mode,length,width,bearing,cw=code:match("^(%a+)x(%d+)x(%d+)x(%d+)x([01])$")
        local angle=math.rad(number(bearing,0,360))
        local dist=number(length,0,148000)
        if mode=="race" and dist>0 then
            params.pattern="Race-Track"
            params.point2={x=p.x+math.cos(angle)*dist,y=p.z+math.sin(angle)*dist}
        elseif mode=="anchor" or mode=="radius" then
            params.pattern="Anchored"
            params.hotLegDir=angle
            params.legLength=mode=="radius" and 0 or dist
            params.width=number(width,1,92500)
            params.clockWise=cw=="1"
        else error("盘旋方式或距离无效",0) end
    end
    return {id="Orbit",number=1,enabled=true,auto=false,params=params}
end
local function assignCall(cfg,count)
    if not cfg.call or cfg.call=="0" then return end
    local ix,word=cfg.call:match("^(%d+)x(%x+)$")
    local numeric=cfg.call=="N"
    local prefix=not numeric and unhex(word) or ""
    local start=numeric and 100 or math.max(1,cfg.flight)
    local last=numeric and (1000-count) or cfg.flight==0 and 9 or cfg.flight
    if cfg.member<1 or cfg.member+count>10 or start>last then error("呼号编号超限",0) end
    for f=start,last do
        local names,calls={},{}
        for i=1,count do
            local no=cfg.member+i-1
            local name=numeric and tostring(f+i-1) or (prefix..f..no)
            if usedCalls[name] or Group.getByName(name) or Unit.getByName(name) or protected[name] then break end
            names[i]=name
            calls[i]=numeric and tonumber(name) or {tonumber(ix),f,no,name=name}
        end
        if #names==count then return names,calls end
    end
    error("呼号已占用，请选择其他呼号或编号",0)
end
local function addSupport(points,cfg)
    local tasks=points[1].task.params.tasks
    local function add(id,p)
        tasks[#tasks+1]={number=#tasks+1,id=id,enabled=true,auto=false,params=p}
    end
    if cfg.support then
        add(cfg.role=="tanker" and "Tanker" or "AWACS",{})
    end
    if cfg.linkId then add("WrappedAction",{action={id="EPLRS",params={value=true,groupId=cfg.linkId}}}) end
    if not cfg.hz then return end
    add("WrappedAction",{action={id="SetFrequency",params={frequency=cfg.hz,modulation=cfg.mod,power=10}}})
    if cfg.beacon then add("WrappedAction",{action={id="ActivateBeacon",params=cfg.beacon}}) end
end
local function place(a)
    local cfg=settings(a)
    local cid=number(a[2],0,1000)
    local kind,model,chaff,flare,dbCap=a[3]:match("^(%a+)x(%x+)x(%d+)x(%d+)x(%d+)$")
    model=unhex(model)
    local cat=({air=0,helo=1,ground=2,ship=3})[kind]
    if not cat then error("无效类型",0) end
    local count=number(a[5],1,cat<2 and 4 or 50)
    if count%1~=0 then error("编组数量无效",0) end
    local way=13+count*3
    if #a>=way then
        if cat>=2 or a[9]~="idle" or a[way]~="way" or (#a-way)%3~=0 or #a-way<3 or #a-way>72 then
            error("预设航路无效，请选择普通飞行任务",0)
        end
    elseif #a~=way-1 then error("成员位置不完整",0) end
    local support=a[9]=="support" or a[9]=="awacs" or a[9]=="tanker"
    if support and a[9]~="support" and a[9]~=cfg.role then error("机型与支援任务不符",0) end
    if support and cfg.role~="awacs" and cfg.role~="tanker" then error("该型号没有支援任务",0) end
    local plan=planFor(kind,support and "orbit" or a[9],a[10],a[4],a[12],countrySide(cid))
    local speed=plan.speed
    local agl=a[6]=="A"
    local heading=math.rad(number(a[8],0,360))
    local payload
    if cat<2 then
        local cap=capacity(model)
        if cap<=0 then cap=tonumber(dbCap) end
        local fuel=number(a[7],0,999999)
        if cap>0 and fuel>cap then error("超过最大内油 "..cap.." kg",0) end
        if fuel==0 and cap<=0 then error("未取得机型油量，请手动输入内油 kg",0) end
        payload={fuel=fuel>0 and fuel or cap,chaff=tonumber(chaff),flare=tonumber(flare),gun=100,pylons={}}
        if a[11]~="-" then
            for part in a[11]:gmatch("[^.]+") do
                local p,code=part:match("^(%d+)x(%x+)$")
                payload.pylons[number(p,1,128)]={CLSID=unhex(code)}
            end
        end
    end
    local n
    repeat
        counter=counter+1
        n="SD-"..math.floor(timer.getTime()).."-"..counter
    until not Group.getByName(n) and not Unit.getByName(n.."-1") and not protected[n]
    local names,calls=assignCall(cfg,count)
    if names then n=names[1] end
    local pool=links[cat<2 and 1 or 2]
    if cfg.link then
        for id=1,99 do if not pool[id] then cfg.linkId=id;break end end
    end
    local units,points={},{}
    for i=1,count do
        local k=13+(i-1)*3
        local p=location(a[k],a[k+1])
        local u={name=n.."-"..i,type=model,skill=cfg.skill,x=p.x,y=p.z,heading=heading,playerCanDrive=false}
        if names then u.name,u.callsign=names[i],calls[i] end
        if Unit.getByName(u.name) then error("单位名称冲突",0) end
        if cat<2 then
            local height=number(a[k+2],0,20000)
            if agl and height<(kind=="helo" and 30 or 100) then error("飞行高度过低",0) end
            local wp=waypoint(p,kind,speed,height,false,agl)
            u.alt,u.alt_type,u.speed,u.psi=wp.alt,"BARO",speed/3.6,-heading
            u.payload=copy(payload)
            u.onboard_num=string.format("%03d",((counter-1)*4+i)%1000)
            if i==1 then
                points[1]=wp
                if a[way] then
                    for j=way+1,#a,3 do
                        local dest=location(a[j],a[j+1])
                        points[#points+1]=waypoint(dest,kind,speed,number(a[j+2],0,15000),false,agl)
                    end
                else
                    local ahead=kind=="helo" and 1400 or 6500
                    local x,z=p.x+math.cos(heading)*ahead,p.z+math.sin(heading)*ahead
                    local dest={x=x,z=z,y=math.max(0,land.getHeight({x=x,y=z}))}
                    points[2]=waypoint(dest,kind,speed,height,false,agl)
                end
                if plan.role=="orbit" or plan.role=="auto" then
                    local orbit=orbitTask(cfg.orbit,{x=points[2].x,z=points[2].y},speed,points[2].alt)
                    points[2].task.params.tasks[1]=orbit
                    if orbit.params.point2 then
                        local q=orbit.params.point2
                        points[3]=waypoint({x=q.x,y=points[2].alt,z=q.y},kind,speed,points[2].alt,true)
                    end
                end
            end
        else
            surfacePoint(p,kind,plan.mode)
            if i==1 then
                points[1]=movePoint(p,kind,kind=="ground" and 0 or speed,plan.mode)
                if kind=="ship" and speed>0 and plan.role~="target" then
                    local ahead=2000
                    local finish={x=p.x+math.cos(heading)*ahead,z=p.z+math.sin(heading)*ahead}
                    if pcall(surfacePoint,finish,kind,plan.mode) then points[2]=movePoint(finish,kind,speed,plan.mode) end
                end
            end
        end
        units[i]=u
    end
    local group={name=n,x=units[1].x,y=units[1].y,visible=true,hidden=false,hiddenOnPlanner=false,hiddenOnMFD=false,
        lateActivation=false,uncontrolled=false,start_time=0,task=cat==2 and "Ground Nothing" or "Nothing",tasks={},
        route={points=points},units=units}
    if cat<2 and not support and kind=="air" then
        local ok,desc=pcall(Unit.getDescByName,model)
        local attr=ok and desc and desc.attributes or {}
        if attr.Fighters or attr.Interceptors then group.task="CAP"
        elseif attr.Battleplanes then group.task="CAS" end
    end
    if roles[plan.role] then group.task=({cap="CAP",cas="CAS",sead="SEAD",antiship="Antiship Strike"})[plan.role] end
    if cfg.hz then
        group.radioSet=true
        group.taskSelected=true
        group.frequency,group.modulation,group.communication=cfg.hz/1000000,cfg.mod,true
        if cat==3 then
            for _,v in ipairs(units) do v.frequency,v.modulation=group.frequency,cfg.mod end
        end
        cfg.support=support
        if support then
            plan.role=cfg.role
            group.task=cfg.role=="tanker" and "Refueling" or "AWACS"
        end
    end
    addSupport(points,cfg)
    local g=coalition.addGroup(cid,cat,group)
    if not g then error("DCS 未创建该编组，请核对国家或模组",0) end
    if cfg.linkId then pool[cfg.linkId]=true end
    for _,name in ipairs(names or {}) do usedCalls[name]=true end
    created[n]={time=timer.getTime(),gid=g:getID(),unit=units[1].name,path=routeCoordinates(points),levels=heightsOf(points),label=model,config=cfg,calls=names,linkPool=cat<2 and 1 or 2,role=plan.role,fuel=payload and payload.fuel or 0}
    attach(g,plan)
    return n
end
local function giveOrder(t,a)
    local g=t.g
    local service=a[3]=="tanker" or a[3]=="awacs"
    local born=created[t.name]
    local cfg=born and born.config or {}
    if service then
        local key=a[3]=="tanker" and "Tankers" or "AWACS"
        local desc=t.unit:getDesc() or {}
        if cfg.role~=a[3] and not (desc.attributes or {})[key] then error("机型不支持此支援任务",0) end
    end
    local plan=planFor(t.kind,service and "orbit" or a[3],a[4],a[5],a[6],g:getCoalition())
    if plan.role=="target" or plan.role=="auto" or roles[plan.role] or plan.role=="intercept" or plan.role=="airhold" then
        plans[g:getName()]=nil
        tickPlan(g,plan,timer.getTime())
    elseif plan.role=="idle" then
        g:getController():resetTask()
    elseif plan.role=="orbit" then
        local p=t.unit:getPoint()
        local orbit=orbitTask(a[7],p,plan.speed,p.y)
        local start=waypoint(p,t.kind,plan.speed,p.y,true)
        local dest=orbit.params.point2 or {x=p.x+1000,y=p.z}
        local points={start,waypoint({x=dest.x,y=p.y,z=dest.y},t.kind,plan.speed,p.y,true)}
        local updated=copy(cfg)
        updated.support=service or cfg.support
        updated.orbit=a[7] or "circle"
        if service then updated.role=a[3] end
        if updated.support then plan.role=updated.role end
        addSupport(points,updated)
        local tasks=start.task.params.tasks
        orbit.number=#tasks+1
        tasks[orbit.number]=orbit
        g:getController():setTask({id="Mission",params={route={points=points}}})
        if born then born.config=updated end
    end
    local state=plan.state
    attach(g,plan)
    plan.state=state or "已下达"
    return "已交给 DCS 控制器 · "..plan.state
end

local function message(t,a)
    local duration,hex=tonumber(a[4]),a[5]
    if tostring(t.g:getID())~=a[3] or #a~=5 then error("收件编组已改变",0) end
    if not duration or duration%1~=0 or duration<1 or duration>600 then error("持续时间须为 1 至 600 秒",0) end
    if #hex>4096 or #hex%2~=0 or hex:find("[^%x]") then error("消息编码无效",0) end
    local text=hex:gsub("%x%x",function(k) return string.char(tonumber(k,16)) end)
    if not text:find("%S") or text:gsub("\n",""):find("%c") then error("消息为空或含控制字符",0) end
    trigger.action.outTextForGroup(tonumber(t.g:getID()),text,duration,false)
    return "已向 "..t.name.." 发送消息 · "..duration.." 秒"
end
local function dropSpot(l)
    if l.spot then pcall(function()l.spot:destroy()end) end
    l.spot,l.sample,l.mismatch,l.previous=nil,nil,nil,nil
end
local function dropSource(l)
    dropSpot(l)
    if l.group then
        local ok=pcall(function()
            if l.group:isExist() and l.group:getID()==laserGroups[l.name] then l.group:destroy() end
        end)
        if not ok then return false end
        laserGroups[l.name]=nil
    end
    l.source,l.group,l.configured=nil,nil,nil
    l.replaceSince=nil
    return true
end
local function stopLaser(code)
    local l=lasers[code]
    if not l then return end
    l.stopping=true
    if not dropSource(l) then return false end
    lasers[code]=nil
    return true
end
local function laserUnit(key)
    local id,uid,member=key:match("^u(s%d+)x(s%d+)x(s%d+)$")
    if id then
        local item=statics[uid]
        if item and item.id==id and uid==member then
            local o=item.object
            if o:isExist() and (o:getLife() or 1)>0 then return o end
        end
    elseif key:match("^u%d+x%d+x%d+$") then
        local _,u=resolveTarget(key)
        return u
    end
end
local function aim(l)
    local p=l.point
    if not p then
        -- Bind once to the selected member. Snapshot rows can temporarily
        -- disappear or be renumbered while the original DCS object is alive.
        local target=l.unit
        if not target then
            target=laserUnit(l.target)
            if not target then error("目标已离场",0) end
            l.unit=target
            l.unitID=tostring(target:getID())
            l.unitName=target:getName()
            l.static=l.target:sub(1,2)=="us"
            if not l.static then l.groupID=tostring(target:getGroup():getID()) end
        end
        if not target:isExist() or tostring(target:getID())~=l.unitID or target:getName()~=l.unitName
            or (target:getLife() or 1)<=0 then return nil end
        if not l.static and (not target:isActive() or tostring(target:getGroup():getID())~=l.groupID) then return nil end
        p=target:getPoint()
    end
    return {x=p.x,y=p.y+1,z=p.z}
end
local function laserCountry()
    local fallback
    for _,side in ipairs({"blue","red","neutrals"}) do
        for _,c in pairs((env.mission.coalition[side] or {}).country or {}) do
            if c.id==2 or c.id==80 then return c.id end
            fallback=fallback or c.id
        end
    end
    return fallback or error("没有可用的照射源所属国家",0)
end
local function orbitSource(l,p)
    l.group:getController():setTask({id="Orbit",params={pattern="Circle",point={x=p.x,y=p.z},
        altitude=math.max(5500,p.y+3000),speed=100}})
    l.center=p
end
local function createSource(l,p)
    local name
    repeat
        counter=counter+1
        name="SD-Laser-"..math.floor(timer.getTime()*1000).."-"..counter
    until not Group.getByName(name) and not Unit.getByName(name.."-1") and not protected[name]
    l.name=name
    l.token=l.token or ("a"..counter)
    local alt=math.max(5500,p.y+3000)
    local start={x=p.x-1000,z=p.z,y=alt}
    local unit={name=name.."-1",type="MQ-9 Reaper",skill="Excellent",x=start.x,y=start.z,
        alt=alt,alt_type="BARO",speed=100,heading=0,psi=0,onboard_num="099",
        callsign={1,1,1,name="Enfield11"},payload={pylons={},fuel=1000,chaff=0,flare=0,gun=0}}
    -- Put visibility commands in the initial route. Touch the live controller
    -- only after the newly spawned group has finished initialization.
    local wp=waypoint(start,"air",360,alt,true,false)
    for i,id in ipairs({"SetInvisible","SetImmortal"}) do
        wp.task.params.tasks[i]={number=i,id="WrappedAction",enabled=true,auto=false,
            params={action={id=id,params={value=true}}}}
    end
    local dest=waypoint(p,"air",360,alt,false,false)
    dest.task.params.tasks[1]=orbitTask("circle",p,360,alt)
    local data={name=name,x=start.x,y=start.z,task="Nothing",visible=false,hidden=true,
        hiddenOnPlanner=true,hiddenOnMFD=true,uncontrolled=false,lateActivation=false,
        start_time=0,tasks={},units={unit},route={points={wp,dest}}}
    l.group=coalition.addGroup(laserCountry(),0,data)
    if not l.group then error("无法创建空中照射源",0) end
    laserGroups[name]=l.group:getID()
    l.readyAt=timer.getTime()+2
    l.center=p
    l.source=l.group:getUnit(1)
    if not l.source or not l.source:isExist() then error("空中照射源未就绪",0) end
end
local function makeSpot(l,code,p)
    l.spot=Spot.createLaser(l.source,{x=0,y=-1,z=0},p,tonumber(code))
    if not l.spot then error("无法创建激光",0) end
end
local function steerSource(l,p)
    if not l.configured then
        local ctl=l.group:getController()
        ctl:setCommand({id="SetInvisible",params={value=true}})
        ctl:setCommand({id="SetImmortal",params={value=true}})
        ctl:setOption(AI.Option.Air.id.ROE,AI.Option.Air.val.ROE.WEAPON_HOLD)
        l.configured=true
    end
    if (p.x-l.center.x)^2+(p.z-l.center.z)^2>3000^2 then orbitSource(l,p) end
end
local function sourceBlocked(l,p)
    local src=l.source:getPoint()
    local far=(src.x-p.x)^2+(src.z-p.z)^2>7500^2
    return land.isVisible and land.isVisible(src,p)==false,far
end
local function checkSource(l,p,now)
    if now<l.readyAt then return end
    l.readyAt=now+1
    -- A controller not yet ready must never cancel a valid laser spot.
    pcall(steerSource,l,p)
    local ok,blocked,far=pcall(sourceBlocked,l,p)
    if not ok then return end
    l.obstructed=blocked
    if not blocked and not far then l.replaceSince=nil;return end
    l.replaceSince=l.replaceSince or now
    if now-l.replaceSince>=2 and now>=(l.replaceAfter or 0) then
        l.replaceAfter=now+15
        l.replace=true
    end
end
local function closeToSpot(p,s)
    return p and (p.x-s.x)^2+(p.y-s.y)^2+(p.z-s.z)^2<=1.5^2
end
local function updateSpot(l,code,p,now)
    if not l.spot then makeSpot(l,code,p) end
    if l.spot:setPoint(p)==false then error("spot update failed") end
    -- Read back the actual Spot instead of reporting the requested point.
    -- Some DCS builds expose no usable readback; keep updating in that case.
    local ok,actual=pcall(function()return l.spot:getPoint()end)
    if not ok or type(actual)~="table" or type(actual.x)~="number" or
        type(actual.y)~="number" or type(actual.z)~="number" then
        l.sample,l.state,l.mismatch=nil,"unverified",nil
        return
    end
    l.sample=actual
    local previous=l.previous
    l.previous=p
    if closeToSpot(p,actual) then
        l.mismatch,l.state=nil,"tracked"
        return
    end
    l.state="offset"
    -- A readback one tick behind is not evidence of a frozen spot.
    if closeToSpot(previous,actual) then l.mismatch=nil;return end
    l.mismatch=l.mismatch or now
    if now-l.mismatch>=.4 and now>=(l.repairAfter or 0) then
        l.repairAfter=now+2
        dropSpot(l)
        l.state="recovering"
        makeSpot(l,code,p)
    end
end
local function track(l,code,now,p)
    local alive,valid=pcall(function()return l.source:isExist() and l.source:getLife()>0 end)
    if not alive or not valid or l.replace then
        if not dropSource(l) then error("source cleanup pending") end
        l.replace=nil
        createSource(l,p)
    end
    checkSource(l,p,now)
    updateSpot(l,code,p,now)
end
local function followLaser(code,now)
    local l=lasers[code]
    if not l then return end
    local function finish()
        if stopLaser(code)==false then return now+1 end
    end
    if l.stopping or not SkyDirectorV1 or SkyDirectorV1.planOwner~=planOwner then return finish() end
    local ok,p=pcall(aim,l)
    l.updated=now
    if not ok or not p then
        -- Never leave the spot painting the last known position of a lost unit.
        dropSpot(l)
        l.state="recovering"
        l.lostAt=l.lostAt or now
        if now-l.lostAt>=1 then return finish() end
        return now+.1
    end
    l.lostAt=nil
    local updated,err=pcall(track,l,code,now,p)
    if not updated then
        dropSpot(l)
        l.state="recovering"
        l.failedAt=l.failedAt or now
        if now-l.failedAt>=10 then
            if env.warning then env.warning("SkyDirector laser "..code.." stopped: "..tostring(err)) end
            return finish()
        end
        return now+.25
    end
    l.failedAt=nil
    return now+((l.point or l.static) and .2 or .05)
end
local function laser(a)
    local code=a[2]
    if not code or not code:match("^1[1-7][1-8][1-8]$") then error("激光编码无效",0) end
    local old=lasers[code]
    if a[1]=="unlase" then
        if not old or old.token~=a[3] or old.target~=a[4] then error("照射已结束或已更改",0) end
        if not stopLaser(code) then error("照射源清理失败，正在重试",0) end
        return "已停止照射 "..code
    end
    if old then error("编码已占用，请先停止原照射",0) end
    local l={target=a[3]}
    if a[3]=="point" and #a==5 then
        l.lat,l.lon=a[4],a[5]
        l.point=location(l.lat,l.lon)
    elseif #a~=3 or not a[3]:match("^u") then error("照射目标格式无效",0) end
    local p=aim(l)
    if not p then error("目标已离场",0) end
    lasers[code]=l
    local ok,why=pcall(function()
        createSource(l,p)
        makeSpot(l,code,p)
        timer.scheduleFunction(function(_,now)
            if lasers[code]==l then return followLaser(code,now) end
        end,{},timer.getTime()+.05)
    end)
    if not ok then stopLaser(code);error("无法启动照射 · "..tostring(why),0) end
    return "已开始照射 "..code
end
local function plume(a)
    if #a~=7 or not a[3]:match("^[5-8]$") or not a[4]:match("^%d+$") then error("烟柱参数无效",0) end
    local duration=number(a[4],1,3600)
    local p=location(a[6],a[7])
    if not trigger.action.effectSmokeBig or not trigger.action.effectSmokeStop then error("主机不支持定时烟柱",0) end
    counter=counter+1
    local name="SD-Smoke-"..math.floor(timer.getTime()*1000).."-"..counter
    trigger.action.effectSmokeBig(p,tonumber(a[3]),.8,name)
    local ok=pcall(timer.scheduleFunction,function()
        trigger.action.effectSmokeStop(name)
    end,nil,timer.getTime()+duration)
    if not ok then trigger.action.effectSmokeStop(name);error("无法安排烟柱停止",0) end
    return "已投放烟柱 · "..duration.." 秒"
end
local function command(line)
    local a={}
    for s in line:gmatch("%S+") do a[#a+1]=s end
    local op,id,value=a[1],tonumber(a[2]),a[3]
    if op=="autolase" or op=="unlase" then return laser(a) end
    if op=="plume" then return plume(a) end
    if op=="place" then return place(a) end
    if op=="blast" then return blastList(value) end
    if op=="smoke" or op=="flare" then
        local p=location(a[6],a[7])
        p.y=p.y+2
        if op=="smoke" then
            local color=({green=0,red=1,white=2,orange=3,blue=4})[value]
            if not color then error("烟雾颜色无效",0) end
            trigger.action.smoke(p,color)
        else
            local color=({green=0,red=1,white=2,yellow=3})[value]
            if not color then error("信号弹颜色无效",0) end
            trigger.action.signalFlare(p,color,0)
        end
        return "OK"
    end
    local t
    if op=="spawn" then
        t=library[id]
        if not t then error("模板已失效",0) end
    else
        local known=objects[id]
        t=known and inspect(Group.getByName(known.name))
        if not t or t.id~=id then error("原编组已离场",0) end
        if op=="message" then return message(t,a) end
        if t.lock~="" then error(t.lock,0) end
        if op=="order" then return giveOrder(t,a) end
        if op=="delete" then
            -- DCS can keep a destroyed group addressable until the next simulation tick.
            -- The service confirms disappearance by group and unit ID on a later snapshot.
            t.g:destroy()
            return "OK"
        end
        if op=="roe" then
            local opt=t.kind=="ship" and AI.Option.Naval or t.kind=="ground" and AI.Option.Ground or AI.Option.Air
            local choice=({hold="WEAPON_HOLD",returnFire="RETURN_FIRE",open="OPEN_FIRE"})[value]
            local v=choice and opt.val.ROE[choice]
            if v==nil then error("当前类型不支持该规则",0) end
            t.g:getController():setOption(opt.id.ROE,v)
            if value~="open" then
                local prev=plans[t.name]
                if prev and (prev.role=="auto" or prev.role=="target" or roles[prev.role] or prev.role=="intercept") then
                    plans[t.name]=nil
                    t.g:getController():resetTask()
                end
            end
            roe[id]=value
            return "OK"
        end
    end
    local speed=validSpeed(t.kind,a[4])
    local alt=number(a[5],0,15000)
    local agl=value:sub(1,4)=="agl."
    if agl then
        if t.kind~="helo" or alt<30 then error("离地高度仅适用于直升机且至少 30 米",0) end
        value=value:sub(5)
    end
    if op=="spawn" then return spawn(t,location(a[6],a[7]),speed,alt,value,agl) end
    if op~="route" or #a<7 or #a>53 or #a%2==0 then error("航路格式错误",0) end
    if speed<=0 then error("行进速度必须大于 0",0) end
    local mode=value=="-" and "off" or value
    local function point(p,initial)
        if t.kind=="ground" or t.kind=="ship" then
            if not initial then surfacePoint(p,t.kind,mode) end
            return movePoint(p,t.kind,speed,mode)
        end
        return waypoint(p,t.kind,speed,alt,initial,agl)
    end
    local points={point(t.unit:getPoint(),true)}
    local selectedHeights={}
    local prev=t.unit:getPoint()
    for i=6,#a,2 do
        local dest=location(a[i],a[i+1])
        if agl then
            local dx,dz=dest.x-prev.x,dest.z-prev.z
            local segments=math.min(8,math.ceil(math.sqrt(dx*dx+dz*dz)/850))
            for s=1,segments-1 do
                local x,z=prev.x+dx*s/segments,prev.z+dz*s/segments
                local mid={x=x,z=z,y=math.max(0,land.getHeight({x=x,y=z}))}
                points[#points+1]=waypoint(mid,t.kind,speed,alt,false,true)
            end
        end
        points[#points+1]=point(dest,false)
        -- Use the same resolved BARO height passed to DCS. The initial unit
        -- position and interpolated AGL points are not user waypoints.
        if t.kind=="air" or t.kind=="helo" then
            selectedHeights[#selectedHeights+1]=heightField(points[#points])
        end
        prev=dest
    end
    local born=created[t.name]
    if born and born.config then
        local config=born.config
        addSupport(points,config)
        if config.support and #points>1 then
            local last=points[#points]
            last.task.params.tasks[1]=orbitTask(config.orbit,{x=last.x,z=last.y},speed,last.alt)
        end
    end
    t.g:getController():setTask({id="Mission",params={route={points=points}}})
    attach(t.g,{kind=t.kind,role="route",mode=mode,speed=speed,queue={},index=1})
    routes[id]=table.concat(a,",",6)
    routeHeights[id]=#selectedHeights>0 and table.concat(selectedHeights,",") or nil
    return "OK"
end
-- Sample one bounded strip in the active terrain. Coordinates follow the UI grid,
-- in north-to-south row order. Return signed decimetres, never executable text.
local function surface(lat,lon,width,n,first,rows)
    if (n~=129 and n~=257 and n~=385) or first<0 or first+rows>n or rows*n>1200
        or width<1000 or width>360000 or math.abs(lat)>82 or math.abs(lon)>180 then
        error("bad terrain grid",0)
    end
    local half=(n-1)/2
    local dy=width/((n-1)*111320)
    local dx=dy/math.cos(math.rad(lat))
    local out,point={},{}
    for j=first,first+rows-1 do
        local y=lat+(half-j)*dy
        for i=0,n-1 do
            local p=coord.LLtoLO(y,lon+(i-half)*dx,0)
            point.x,point.y=p.x,p.z
            local h=land.getHeight(point)
            if not h or h~=h or h< -12000 or h>12000 then error("invalid terrain sample",0) end
            out[#out+1]=math.floor(h*10+.5)
        end
    end
    return table.concat(out," ")
end
local function building(o)
    local p=o:getPoint()
    local ok,desc=pcall(o.getDesc,o)
    local d=ok and desc or {}
    local name=clean(d.typeName or d.displayName or o:getTypeName() or "Scenery"):sub(1,80)
    local key=string.lower(name)
    if key:find("tree",1,true) or key:find("fence",1,true) or key:find("lamp",1,true)
        or key:find("pole",1,true) then return end
    local len,depth,h,bearing=0,0,0,0
    local b=d.box
    if b and b.min and b.max then
        len,depth,h=b.max.x-b.min.x,b.max.z-b.min.z,b.max.y-b.min.y
    end
    local valid,pose=pcall(o.getPosition,o)
    if valid and pose and pose.x and pose.z then
        if len>0 and depth>0 then
            local dx=(b.max.x+b.min.x)/2
            local dz=(b.max.z+b.min.z)/2
            p={x=p.x+dx*pose.x.x+dz*pose.z.x,y=p.y,z=p.z+dx*pose.x.z+dz*pose.z.z}
        end
        local lat,lon=coord.LOtoLL(p)
        local lat2,lon2=coord.LOtoLL({x=p.x+pose.x.x*20,z=p.z+pose.x.z*20,y=p.y})
        bearing=math.deg(math.atan2((lon2-lon)*math.cos(math.rad(lat)),lat2-lat))
    else
        len,depth=0,0
    end
    if len<1 or depth<1 or h<1 or len>600 or depth>600 or h>600 then len,depth,h=0,0,0 end
    local lat,lon=coord.LOtoLL(p)
    return string.format("%.7f\t%.7f\t%.1f\t%.1f\t%.1f\t%.1f\t%s",lat,lon,len,depth,h,bearing,name)
end
local function scenery(y,x,w,index)
    if w<400 or w>6000 or index<0 or index>=64 then error("invalid scenery area",0) end
    local c=coord.LLtoLO(y,x,0)
    local step=w/8
    local a=c.x-w/2+math.floor(index/8)*step
    local b=c.z-w/2+(index%8)*step
    local area={id=world.VolumeType.BOX,params={min={x=a,y=-1000,z=b},max={x=a+step,y=10500,z=b+step}}}
    local out,seen={},0
    world.searchObjects(Object.Category.SCENERY,area,function(o)
        seen=seen+1
        local ok,line=pcall(building,o)
        if ok and line then out[#out+1]=line end
        return seen<72
    end)
    return (seen>=72 and "1" or "0").."\n"..table.concat(out,"\n")
end
SkyDirectorV1={planOwner=planOwner,weapons=weaponFrame,countries=countries,snapshot=function() return snapshot().."\n"..planRows() end,surface=surface,scenery=scenery,dispatch=function(line)
    local ok,v=pcall(command,line)
    if ok and env.info then
        local op,id=line:match("^(%w+) (%d+)")
        env.info("SkyDirector API returned "..tostring(op).." id="..tostring(id).." result="..clean(v))
    end
    return (ok and "Y " or "N ")..clean(v)
end}
return "SD1"
