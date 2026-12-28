-- Read the already initialised DCS mission editor database. No user files
-- are evaluated. The hook retains the mapping between numeric choices and
-- the exact type names / CLSIDs for the duration of this mission.
local function editorCatalog(checkpoint)
    checkpoint=checkpoint or function() end
    local editor=me_db or me_db_api or (package and package.loaded and package.loaded.me_db_api)
    local data=(editor and editor.db) or db
    if not data or not data.Units or not data.Countries then error("DCS editor database unavailable",0) end
    local function text(s) return (tostring(s or ""):gsub("[%c]"," ")) end
    local function id(t) return t.type or t.Name end
    local rows,types,countries,weapons={},{},{},{}
    local function row(...)
        local t={...}
        for i=1,#t do t[i]=text(t[i]) end
        rows[#rows+1]=table.concat(t,"\t")
        checkpoint()
    end
    local sets={{"air","Planes","Plane"},{"helo","Helicopters","Helicopter"},{"ground","Cars","Car"},{"ship","Ships","Ship"}}
    for _,c in pairs(data.Countries) do
        if type(c)=="table" and tonumber(c.WorldID) and not countries[c.WorldID] then
            countries[c.WorldID]=true
            row("N",c.WorldID,c.Name,c.InternationalName or c.OldID or c.Name)
            for _,set in ipairs(sets) do
                for _,v in pairs(((c.Units or {})[set[2]] or {})[set[3]] or {}) do
                    local name=type(v)=="table" and id(v) or v
                    if type(name)=="string" then
                        types[name]=types[name] or {}
                        types[name][c.WorldID]=true
                    end
                end
            end
        end
    end
    for _,cat in pairs((data.Weapons or {}).Categories or {}) do
        for _,l in pairs(cat.Launchers or {}) do
            checkpoint()
            if l.CLSID then
                weapons[l.CLSID]=l.displayName or l.DisplayName or l.Name
                row("W",0,l.CLSID,l.Picture or "",cat.Name or "",tonumber(l.Weight) or "",tonumber(l.Count) or "",weapons[l.CLSID] or "")
            end
        end
    end
    local function constraints(source)
        local list={}
        for _,r in pairs(type(source)=="table" and source or {}) do
            if type(r)=="table" and r.station then
                list[#list+1]=r.station.."="..(r.loadout and table.concat(r.loadout,"|") or "*")
            end
        end
        return table.concat(list,";")
    end
    local translated={}
    local function label(clsid,w,launcher)
        if translated[clsid] then return translated[clsid] end
        if type(get_weapon_display_name_by_clsid)=="function" then
            local ok,value=pcall(get_weapon_display_name_by_clsid,clsid)
            if ok and type(value)=="string" and value~="" then translated[clsid]=value;return value end
        end
        return weapons[clsid] or w.displayName or w.DisplayName or launcher.displayName or clsid
    end
    -- Matches me_aircraft.getCallnames. Group countries sharing a roster
    -- instead of serializing one copy per country per aircraft.
    local function callsigns(index,key,unit)
        local sets={}
        local function lookup(cid)
            return data.getCallnames and data.getCallnames(cid,key) or
                data.getUnitCallnames and data.getUnitCallnames(cid,unit.attribute or unit.Attributes)
        end
        local ids={[2]=true}
        for cid in pairs(types[key] or {}) do ids[cid]=true end
        for cid in pairs(ids) do
            checkpoint()
            local ok,list=pcall(lookup,cid)
            if ok and type(list)=="table" then
                local options={}
                for id,v in pairs(list) do
                    if tonumber(id) and type(v)=="table" and v.Name and not v.Name:find("[;=]") then
                        options[#options+1]=id.."="..v.Name
                    end
                end
                if #options>0 then
                    table.sort(options)
                    local code=table.concat(options,";")
                    sets[code]=sets[code] or {}
                    table.insert(sets[code],cid)
                end
            end
        end
        for code,ids in pairs(sets) do row("K",index,table.concat(ids,","),code) end
    end
    local count,models=0,{}
    for _,set in ipairs(sets) do
        for _,unit in pairs((data.Units[set[2]] or {})[set[3]] or {}) do
            local key=id(unit)
            if type(key)=="string" and not models[key] and key~="" then
                count=count+1
                models[key]=count
                local list,attr={},{}
                for c in pairs(types[key] or {}) do list[#list+1]=c end
                for k,v in pairs(unit.attribute or unit.Attributes or {}) do
                    if type(v)=="string" then attr[#attr+1]=v elseif type(k)=="string" and v then attr[#attr+1]=k end
                end
                local cm=type(unit.passivCounterm)=="table" and unit.passivCounterm or {}
                row("U",count,set[1],key,unit.DisplayName or unit.Name or key,tonumber(unit.M_fuel_max) or 0,
                    table.concat(list,","),table.concat(attr,","),tonumber(type(cm.chaff)=="table" and cm.chaff.default or cm.chaff) or 0,tonumber(type(cm.flare)=="table" and cm.flare.default or cm.flare) or 0,
                    math.floor(tonumber(unit.ThreatRange or unit.threatRange) or 0),unit.TACAN and 1 or 0,unit.EPLRS==true and 1 or 0,
                    (function()
                        local taskIds={}
                        for _,v in pairs(unit.Tasks or {}) do
                            local id=type(v)=="table" and (v.WorldID or v.id) or v
                            if tonumber(id) then taskIds[#taskIds+1]=id end
                        end
                        return table.concat(taskIds,",")
                    end)())
                if set[1]=="air" or set[1]=="helo" then
                    callsigns(count,key,unit)
                    row("M",count,tonumber(unit.M_empty) or "",tonumber(unit.M_max) or "")
                    for k,radio in ipairs(type(unit.panelRadio)=="table" and unit.panelRadio or {}) do
                        for channel,preset in ipairs(type(radio.channels)=="table" and radio.channels or {}) do
                            if type(preset)=="table" and tonumber(preset.default) then
                                row("R",count,k,channel,preset.default,radio.name or radio.id or "",preset.name or "",preset.modulation or "")
                            end
                        end
                    end
                    for index,station in pairs(unit.Pylons or {}) do
                        local p=tonumber(station.Number) or tonumber(index)
                        if p and p>=1 and p<=128 then
                            local seen={}
                            for _,launcher in pairs(station.Launchers or {}) do
                                local clsid=launcher.CLSID
                                if type(clsid)=="string" and clsid~="" and clsid~="<CLEAN>" and not seen[clsid] then
                                    seen[clsid]=true
                                    local w=((data.Weapons or {}).ByCLSID or {})[clsid] or {}
                                    row("P",count,p,clsid,label(clsid,w,launcher),
                                        constraints(launcher.required),constraints(launcher.forbidden))
                                end
                            end
                        end
                    end
                end
            end
        end
    end
    if count==0 then error("empty editor database",0) end
    return table.concat(rows,"\n")
end
return editorCatalog
