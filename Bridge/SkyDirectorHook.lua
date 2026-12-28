-- SkyDirector v1. Server profile hook. No network listener and no web-supplied code.
local d=DCS or Sim
if not d or not lfs or not io then return end
local root=lfs.writedir().."Scripts/SkyDirector/"
local function read(name,max)
    local f=io.open(root..name,"rb")
    if not f then return end
    local value=f:read(max or "*a")
    f:close()
    return value
end
local function write(name,s)
    local tmp=root..name..".tmp"
    local f=io.open(tmp,"wb")
    if not f then return end
    local _,err=f:write(s)
    f:close()
    if err then error("write failed: "..tostring(err)) end
    os.remove(root..name)
    local moved,why=os.rename(tmp,root..name)
    -- A short-lived Windows reader can deny deletion. Losing one replaceable
    -- sample must not tear down the mission session or re-register its handlers.
    if not moved then
        if name=="state" or name=="weapons" or name=="reply" then return false end
        error("publish "..name..": "..tostring(why))
    end
    return true
end
local source=read("Mission.lua")
if not source then return end
local invoke,session,lastId,answer,mission
local nextTick,nextState,joinUntil=0,0,0
local started=false
local nextSample,prevFrame,peakFrame,peakHook,nextStats=0,nil,0,0,0
local stats=""
local function performance(now)
    if now>=nextStats then
        local ping=-1
        if net.get_player_list and net.get_player_info then
            local ok,players=pcall(net.get_player_list)
            if ok and type(players)=="table" then
                for _,id in pairs(players) do
                    if id~=1 then
                        local valid,delay=pcall(net.get_player_info,id,"ping")
                        if valid and type(delay)=="table" then delay=delay.ping end
                        if not valid or not tonumber(delay) then valid,delay=pcall(net.get_stat,id,"ping") end
                        if valid and tonumber(delay) then ping=math.max(ping,tonumber(delay)) end
                    end
                end
            end
        end
        stats=string.format("\nPERF\t%.3f\t%.3f\t%.0f",peakFrame*1000,peakHook*1000,ping)
        nextStats,peakFrame,peakHook=now+2,0,0
    end
    return stats
end
local previousWeapons,lastWeaponsAt,catalogJob
local terrainJob,cityJob,townSession
local function reset()
    terrainJob,cityJob,townSession=nil,nil,nil
    started=false
    nextSample,prevFrame,peakFrame,peakHook,nextStats,stats=0,nil,0,0,0,""
    previousWeapons=nil
    catalogJob=nil
    invoke,session,lastId,answer,mission=nil,nil,nil,nil,nil
    nextTick,nextState,joinUntil=0,0,0
end
local function target(state)
    return function(code)
        if state=="mission" then code="return a_do_script("..string.format("%q",code)..")" end
        local r,ok=net.dostring_in(state,code)
        if ok==false then error("DCS "..state..": "..tostring(r)) end
        return r
    end
end

local units,nationIds={},{}
local function parts(s,pat)
    local values={}
    for field in s:gmatch(pat or "%S+") do values[#values+1]=field end
    return values
end
local function hex(s)
    return (s:gsub(".",function(c) return string.format("%02X",c:byte()) end))
end
local function prepareCatalog()
    units,nationIds={},{}
    local database=assert(loadfile(root.."Catalog.lua"))()
    -- Keep the DCS main thread available while enumerating large pylon tables.
    local deadline=os.clock()+.003
    local function checkpoint()
        if catalogJob and os.clock()>=deadline then
            coroutine.yield()
            deadline=os.clock()+.003
        end
    end
    local contents=database(checkpoint)
    local nations={}
    for line in contents:gmatch("[^\n]+") do
        checkpoint()
        local a=parts(line.."\t","([^\t]*)\t")
        if a[1]=="N" then
            nations[#nations+1]=a[2]
            nationIds[a[2]]=true
        elseif a[1]=="U" then
            units[a[2]]={kind=a[3],name=a[4],slots={},capacity=tonumber(a[6]) or 0,chaff=a[9],flare=a[10],attrs=","..a[8]..",",tacan=a[12]=="1",eplrs=a[13]=="1",calls={}}
        elseif a[1]=="K" then
            local options={}
            for id,name in a[4]:gmatch("(%d+)=([^;]+)") do options[tonumber(id)]=name end
            for id in a[3]:gmatch("%d+") do units[a[2]].calls[id]=options end
        elseif a[1]=="P" then
            local slots=units[a[2]].slots
            local choices=slots[a[3]] or {}
            slots[a[3]]=choices
            choices[#choices+1]={clsid=a[4],required=a[6],forbidden=a[7]}
        end
    end
    local membership=invoke("return SkyDirectorV1.countries('"..table.concat(nations,",").."')")
    if not membership or membership=="" then error("DCS country list unavailable") end
    write("catalog","CAT2\t"..session.."\n"..membership.."\n"..contents)
end
-- Accept catalog indexes only. Never execute an application-supplied string.
local function resolve(line)
    local a=parts(line)
    if a[1]~="place" then return line end
    if not nationIds[a[2]] then error("服务器目录中没有该国家",0) end
    local u=units[a[3]]
    if not u then error("服务器目录已变化，请重新选择型号",0) end
    -- Only expand capabilities from the installed editor database.
    if a[13] and a[13]:sub(1,3)=="cfg" then
        local role="none"
        local function has(key) return u.attrs:find(","..key..",",1,true) end
        if u.kind=="ship" and (has("AircraftCarrier") or has("Aircraft Carriers") or u.tacan) then role="carrier"
        elseif has("AWACS") then role="awacs"
        elseif has("Tankers") then role="tanker" end
        local base,ix,flight,member,link,orbit=a[13]:match("^(cfg%..+)%.ops(%d+)x(%d+)x(%d+)x([01])x([%w]+)$")
        if not base then base,ix,flight,member,link,orbit=a[13],"0","0","1","1","circle" end
        local cid=tonumber(a[2])
        local numeric=({[0]=1,[1]=1,[17]=1,[18]=1,[19]=1,[24]=1,[27]=1,[67]=1,[68]=1,[78]=1})[cid]
        local call="0"
        if u.kind=="air" or u.kind=="helo" then
            if numeric then call="N"
            else
                local opts=u.calls[a[2]] or u.calls["2"]
                if not opts then
                    opts=role=="awacs" and {"Overlord","Magic","Wizard","Focus","Darkstar"} or
                        role=="tanker" and {"Texaco","Arco","Shell"} or {"Enfield","Springfield","Uzi","Colt","Dodge","Ford","Chevy","Pontiac"}
                end
                local index=tonumber(ix)
                if index==0 then index=opts[1] and 1 or next(opts) end
                if not index or not opts[index] then error("呼号与当前机型不匹配",0) end
                call=index.."x"..hex(opts[index])
            end
        end
        a[13]=base.."."..role.."."..(u.tacan and "1" or "0").."."..call.."."..flight.."."..member.."."..
            (u.eplrs and link or "0").."."..orbit
    end
    local selected,items={},{}
    if a[11]~="-" then
        for _,s in ipairs(parts(a[11],"[^.]+")) do
            local p,i=s:match("^(%d+)x(%d+)$")
            local l=u.slots[p] and u.slots[p][tonumber(i)]
            if not l or selected[p] then error("无效的机型挂点组合",0) end
            selected[p]=l
            items[#items+1]=p.."x"..hex(l.clsid)
        end
        if #items==0 then error("挂载格式无效",0) end
    end
    for p,l in pairs(selected) do
        local function enforce(rules,need)
            for _,rule in ipairs(parts(rules or "","[^;]+")) do
                local slot,values=rule:match("^(%d+)=(.*)$")
                if not slot then error("挂点限制格式错误",0) end
                local other=selected[slot]
                local choices="|"..values.."|"
                -- CAT2 station= and station=<CLEAN> both require an unused
                -- station. Named rack variants still match their exact CLSID.
                local match=other and (values=="*" or choices:find("|"..other.clsid.."|",1,true))
                if need and not other then
                    match=choices:find("||",1,true) or choices:find("|<CLEAN>|",1,true)
                end
                if need and not match or not need and match then
                    if need and (values=="" or values=="<CLEAN>") then
                        error("挂点 "..p.." 已选挂载要求挂点 "..slot.." 保持空挂。",0)
                    end
                    error("挂点 "..p.." 与 "..tostring(slot).." 搭配不合法",0)
                end
            end
        end
        enforce(l.required,true)
        enforce(l.forbidden,false)
    end
    a[3]=u.kind.."x"..hex(u.name).."x"..math.floor(tonumber(u.chaff) or 0).."x"..math.floor(tonumber(u.flare) or 0).."x"..math.floor(u.capacity+0.5)
    a[11]=#items>0 and table.concat(items,".") or "-"
    return table.concat(a," ")
end

local function connect()
    local names={"scripting","direct","mission","server"}
    for i,call in ipairs({target("scripting"),a_do_script or false,target("mission"),target("server")}) do
        if call then
            local ok,tag=pcall(call,"return env and env.mission and coalition and timer and Group and 'READY' or 'WAIT'")
            if ok and tag=="READY" and call(source)=="SD1" then
                session=tostring(os.time()).."-"..tostring(math.floor(d.getRealTime()*1000))
                mission=tostring(d.getMissionName() or "DCS"):gsub("[%c]"," ")
                invoke=call
                previousWeapons=nil
                if coroutine and coroutine.create then catalogJob=coroutine.create(prepareCatalog)
                else
                    local ok,err=pcall(prepareCatalog)
                    if not ok then write("catalog","ERR2\t"..session.."\t"..tostring(err):gsub("[%c]"," ")) end
                end
                if log then log.write("SkyDirector",log.INFO,"Connected via "..names[i]) end
                return
            end
        end
    end
end
local function beginTerrain()
    local raw=read("terrain.in",180)
    if not raw then return end
    os.remove(root.."terrain.in")
    local sid,rid,expires,y,x,w,n=raw:match("^([%d%-]+) (%x+) (%d+) (%-?%d+%.%d+) (%-?%d+%.%d+) (%d+) (%d+)$")
    if not sid or sid~=session or #rid~=24 then return end
    y,x,w,n,expires=tonumber(y),tonumber(x),tonumber(w),tonumber(n),tonumber(expires)
    if expires<os.time() or expires>os.time()+35 or math.abs(y)>82 or math.abs(x)>180
        or w<1000 or w>360000 or (n~=129 and n~=257 and n~=385) then return end
    terrainJob={sid=sid,rid=rid,expires=expires,y=y,x=x,width=w,n=n,index=0,parts={}}
end
-- Read map metadata as text only. No mission-supplied filenames or Lua execution.
local function loadTowns(theatre)
    if not theatre or not theatre:match("^[%w_%-]+$") then return end
    local folder=({SinaiMap="Sinai",GermanyCW="GermanyColdWar"})[theatre] or theatre
    local rel="Mods/terrains/"..folder.."/Map/towns.lua"
    local file=io.open(rel,"rb") or io.open("../"..rel,"rb")
    local rows={session}
    if file then
        local s=file:read(5000000) or ""
        file:close()
        for lat,lon,name in s:gmatch('latitude%s*=%s*([%d%.%-]+)%s*,%s*longitude%s*=%s*([%d%.%-]+)%s*,%s*display_name%s*=%s*_?%s*%(?%s*"([^"]+)"') do
            if #rows>30000 then break end
            rows[#rows+1]=lat.."\t"..lon.."\t"..name:gsub("[%c]"," ")
        end
    end
    write("towns.cache",table.concat(rows,"\n"))
    townSession=session
end
local function beginCity()
    local raw=read("city.in",180)
    if not raw then return end
    os.remove(root.."city.in")
    local sid,rid,exp,y,x,w=raw:match("^([%d%-]+) (%x+) (%d+) (%-?%d+%.%d+) (%-?%d+%.%d+) (%d+)$")
    if not sid or sid~=session or #rid~=24 then return end
    y,x,w,exp=tonumber(y),tonumber(x),tonumber(w),tonumber(exp)
    if exp<os.time() or exp>os.time()+35 or math.abs(y)>82 or math.abs(x)>180 or w<400 or w>6000 then return end
    cityJob={sid=sid,rid=rid,expires=exp,y=y,x=x,width=w,index=0,parts={}}
end
local function cityFrame()
    local job=cityJob
    if job.sid~=session or not invoke or not d.isServer() or d.getModelTime()<2 or os.time()>job.expires then
        cityJob=nil
        return
    end
    local result=invoke(string.format("return SkyDirectorV1.scenery(%.6f,%.6f,%d,%d)",job.y,job.x,job.width,job.index))
    if type(result)~="string" or not result:match("^[01]\n") then error("invalid scenery data") end
    job.parts[#job.parts+1]=result
    job.index=job.index+1
    if job.index==64 then
        write("city.out",job.rid.." Y "..table.concat(job.parts,"\n"))
        cityJob=nil
    end
end
local function terrainFrame()
    local job=terrainJob
    if not job then return end
    if job.sid~=session or not invoke or not d.isServer() or d.getModelTime()<2 or os.time()>job.expires then
        terrainJob=nil
        return
    end
    -- Spread the work across frames independently from telemetry and commands.
    local rows=math.min(job.n-job.index,math.floor(1200/job.n))
    local result=invoke(string.format("return SkyDirectorV1.surface(%.6f,%.6f,%d,%d,%d,%d)",
        job.y,job.x,job.width,job.n,job.index,rows))
    if type(result)~="string" or not result:match("^[%d %-]+$") then error("invalid terrain data") end
    job.parts[#job.parts+1]=result
    job.index=job.index+rows
    if job.index==job.n then
        write("terrain.out",job.rid.." Y "..table.concat(job.parts," "))
        terrainJob=nil
    end
end
-- Additional crew can be in separate multiplayer slots on the same unit.
-- Export only unit IDs and display names, never network or account identifiers.
local function seatRows()
    local function get(fn,...)
        if fn then
            local ok,v=pcall(fn,...)
            if ok then return v end
        end
    end
    local serverId=get(d.isDedicated) and (get(net.get_server_id) or 1)
    local rows={}
    for _,id in pairs(net.get_player_list() or {}) do
        local info=get(net.get_player_info,id)
        if type(info)~="table" then info={} end
        local name=info.name or get(net.get_name,id) or get(net.get_player_info,id,"name")
        if id~=serverId and type(name)=="string" and name:find("%S") then
            name=name:gsub("[%c]"," ")
            local slot,side=info.slot,info.side
            if net.get_slot then
                local ok,s,v=pcall(net.get_slot,id)
                if ok and v~=nil then slot,side=v,s end
            end
            slot=tostring(slot or get(net.get_player_info,id,"slot") or "")
            local unit=slot:match("^(%d+)$") or slot:match("^(%d+)_%d+$")
            if unit and tonumber(unit)>0 and tonumber(side)~=0 then
                local label=d.UNIT_NAME and get(d.getUnitProperty,tonumber(unit),d.UNIT_NAME)
                rows[#rows+1]="\nCREW\t"..unit.."\t"..name.."\t"..(type(label)=="string" and label:gsub("[%c]"," ") or "")
            else
                rows[#rows+1]="\nONLINE\t"..name
            end
        end
    end
    table.sort(rows)
    return table.concat(rows)
end
local function poll(now)
    if not d.isServer() then
        if session then reset() end
        return
    end
    local stamp=lfs.attributes(root.."active","modification")
    if not stamp or math.abs(os.time()-stamp)>6 then terrainJob,cityJob=nil,nil; nextTick=now+1; return end
    if d.getModelTime()<2 then
        nextTick=now+0.75
        if d.getPause() then
            write("state","E\t任务已加载，请在 DCS 主机上解除暂停。")
        end
        return
    end
    if not invoke then
        connect()
        if not invoke then write("state","E\t任务接口不可用，检查服务器日志及 Hook 版本"); nextTick=now+3; return end
    end
    if catalogJob then return end
    local paused=d.getPause()
    local line=read("request",32769)
    if line then
        local sid,id,expires,body=line:match("^([%d%-]+) (%x+) (%d+) ([%w %.%-]+)$")
        if sid==session and id and #id==24 and id~=lastId and #line<=32768 then
            lastId=id
            answer="N 请求过期或任务已暂停"
            if not paused and tonumber(expires)>=os.time() and tonumber(expires)<=os.time()+5 then
                local success,resolved=pcall(resolve,body)
                if not success then answer="N "..tostring(resolved)
                else answer=invoke("return SkyDirectorV1.dispatch("..string.format("%q",resolved)..")") or "N DCS 未返回执行结果" end
            end
        end
        if sid==session and id==lastId and id and not write("reply",id.." "..answer) then
            -- Leave the request in place. lastId prevents executing it twice.
            return
        end
        os.remove(root.."request")
        -- Publish entity changes on a later frame, after DCS updates its world list.
        local mutation=body and (body:match("^place ") or body:match("^spawn ") or body:match("^delete "))
        -- A burst of up to 50 separate formations must not keep pushing the
        -- snapshot past the desktop's freshness window.
        nextState=mutation and math.min(nextState,now+0.20) or 0
    end
    if now>=nextState then
        local left=math.max(0,math.ceil(joinUntil-now))
        nextState=now+(left>0 and .75 or .50)
        local payload=invoke("return SkyDirectorV1.snapshot()")
        if type(payload)~="string" or payload:sub(1,2)~="H\t" then error("invalid snapshot") end
        if townSession~=session then
            local ok=pcall(loadTowns,payload:match("^H\t([^\t]+)"))
            if not ok then townSession=session end
        end
        local seatsOk,seats=pcall(seatRows)
        write("state","S\t"..session.."\t"..(paused and "1" or "0").."\t"..mission.."\n"..payload..(seatsOk and seats or "").."\nJ\t"..left.."\nG\t2\nFEATURE\torders3\tweapons1\tops2\troster2"..performance(now))
    end
    -- Keep fast projectile updates separate from the much larger unit snapshot.
    -- Publish an empty frame on disappearance, then avoid idle disk writes.
    if not paused or not previousWeapons then
        local ok,frame=pcall(invoke,"return SkyDirectorV1.weapons()")
        if ok and type(frame)=="string" and (frame=="-" or frame:match("^%d+%.%d+\nW\t")) and
            (previousWeapons~=frame or frame~="-" and now-(lastWeaponsAt or 0)>1) then
            local okWrite,published=pcall(write,"weapons",session.."\t"..frame)
            if okWrite and published then
                previousWeapons=frame
                lastWeaponsAt=now
            end
        end
    end
    if not terrainJob then beginTerrain() end
    if not cityJob then beginCity() end
end
local cb={onMissionLoadBegin=reset}
-- Back off while DCS synchronizes a joining client.
-- Do not pause the mission, move native objects or attempt to modify network packets.
local function joined()
    if started and d.isServer() then
        joinUntil=d.getRealTime()+15
    end
end
cb.onPlayerConnect=joined
cb.onPlayerStart=joined
function cb.onSimulationStart()
    reset()
    started=true
end
function cb.onSimulationFrame()
    -- DCS publishes the scripting state while the terrain is still loading.
    -- Calling coordinate APIs at that point can terminate the simulator.
    if not started then return end
    local now=d.getRealTime()
    if prevFrame and invoke then peakFrame=math.max(peakFrame,now-prevFrame) end
    prevFrame=now
    if now>=nextTick then
        nextTick=now+0.10
        local begin=os.clock()
        local ok,why=pcall(poll,now)
        if invoke then peakHook=math.max(peakHook,os.clock()-begin) end
        if not ok then
            if log then log.write("SkyDirector",log.ERROR,tostring(why)) end
            pcall(write,"state","E\t读取任务失败，请检查 dcs.log 中的 SkyDirector 记录")
            invoke,terrainJob,cityJob,catalogJob=nil,nil,nil,nil
            nextTick=now+4
        end
    end
    if catalogJob and invoke and d.isServer() then
        local start=os.clock()
        local ok,err=coroutine.resume(catalogJob)
        peakHook=math.max(peakHook,os.clock()-start)
        if not ok or coroutine.status(catalogJob)=="dead" then
            catalogJob=nil
            if not ok then
                pcall(write,"catalog","ERR2\t"..session.."\t"..tostring(err):gsub("[%c]"," "))
                if log then log.write("SkyDirector",log.ERROR,"Catalog: "..tostring(err)) end
            end
            nextTick=0
        end
        return
    end
    if not terrainJob and not cityJob then return end
    if now<nextSample then return end
    nextSample=now+(now<joinUntil and .06 or .015)
    local sampleStart=os.clock()
    if terrainJob then
        local rid=terrainJob.rid
        local ok,why=pcall(terrainFrame)
        if not ok then
            terrainJob=nil
            pcall(write,"terrain.out",rid.." N terrain unavailable")
            if log then log.write("SkyDirector",log.ERROR,tostring(why)) end
        end
    end
    if cityJob then
        local rid=cityJob.rid
        local ok,why=pcall(cityFrame)
        if not ok then
            cityJob=nil
            pcall(write,"city.out",rid.." N scenery unavailable")
            if log then log.write("SkyDirector",log.ERROR,tostring(why)) end
        end
    end
    peakHook=math.max(peakHook,os.clock()-sampleStart)
end
function cb.onSimulationStop()
    if session then write("state","E\t任务已结束") end
    reset()
end
d.setUserCallbacks(cb)
