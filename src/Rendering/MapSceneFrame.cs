using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace Director;

// Only immutable references and camera constants cross the single-slot
// mailbox. Never capture the Main window, a live roster or a mutable atlas.
internal sealed record MapBackdrop(SceneTile Tile,float[] Camera);
internal sealed record MapSceneFrame(SceneTile Tile,float[] Camera,int Request)
{
    internal MapBackdrop? Behind {get;init;}
}

internal sealed class SceneTile
{
    readonly Model3DGroup model;
    internal readonly MeshGeometry3D Mesh;
    internal readonly BitmapSource Texture;
    internal readonly Rect Uv;
    internal readonly long MeshBytes,TextureBytes;
    internal readonly bool Overview;
    internal const long Budget=96L<<20;
    readonly Model3DGroup? buildings,decks;
    internal readonly long StructureBytes;
    readonly int revision;
    readonly View bounds;
    readonly MapLight light;
    readonly SceneProfile profile;

    // Validate frozen batches once, not once per camera update. The order
    // is the one produced by Terrain: ground, lights, decks, buildings.
    sealed record Batch(bool IsDeck,long Bytes);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Model3DGroup,Batch> batches=new();

    static Batch Inspect(Model3DGroup group)
    {
        long bytes=0;
        bool deck=false;
        foreach(var part in group.Children)
        {
            if(part is not GeometryModel3D {Geometry:MeshGeometry3D mesh,Material:DiffuseMaterial ink} model ||
               !model.Transform.Value.IsIdentity || mesh.TriangleIndices.Count==0 || mesh.TriangleIndices.Count%3!=0)
                return new(false,0);
            bool twoSided=ReferenceEquals(model.BackMaterial,ink);
            if(bytes!=0 && twoSided!=deck)return new(false,0);
            deck=twoSided;
            if(deck)
            {
                if(ink.Brush is not SolidColorBrush {Opacity:1,Color.A:255} ||
                   mesh.Normals.Count!=0 || mesh.Positions.Count*3!=mesh.TriangleIndices.Count*2)
                    return new(false,0);
            }
            else if(model.BackMaterial!=null || ink.Brush is not ImageBrush {Opacity:1} ||
                    mesh.TextureCoordinates.Count!=mesh.Positions.Count)return new(false,0);
            bytes+=mesh.Positions.Count*16L+mesh.TriangleIndices.Count*(deck?8L:4L);
        }
        return new(deck,bytes);
    }

    static bool Layers(Terrain scene,Model3DGroup group,out Model3DGroup? bridges,out long bytes)
    {
        bridges=null;bytes=0;
        var parts=group.Children;
        if(parts.Count is <3 or >5 || !group.Transform.Value.IsIdentity ||
           parts[1] is not AmbientLight || parts[2] is not DirectionalLight)return false;
        bool city=false;
        for(int i=3;i<parts.Count;i++)
        {
            if(parts[i] is not Model3DGroup batch || !batch.Transform.Value.IsIdentity)return false;
            var info=batches.GetValue(batch,Inspect);
            if(info.Bytes==0 || city)return false;
            if(info.IsDeck)
            {
                if(bridges!=null || scene.DeckCount==0)return false;
                bridges=batch;
            }
            else
            {
                if(!ReferenceEquals(scene.BuildingsModel,batch))return false;
                city=true;
            }
            bytes+=info.Bytes;
        }
        return city || scene.BuildingsModel is not {} declared ||
            declared.CheckAccess() && declared.IsFrozen && declared.Children.Count==0;
    }

    internal static bool Supports(Terrain scene,Model3D? model,bool background)
    {
        if(model is not Model3DGroup group || !group.CheckAccess() || !group.IsFrozen ||
           !Terrain.TryRelief(group,out _,out _) || !Layers(scene,group,out _,out long bytes))return false;
        // A very large second urban model stays on WPF instead of doubling
        // the renderer's full material budget for a background alone.
        return !background || bytes<=Budget;
    }

    internal SceneTile(Terrain source, Model3DGroup model)
    {
        this.model=model;
        Overview=source.Overview || source.Data.Local==null;
        (revision,bounds,light,profile)=(source.Revision,source.Bounds,source.Light,source.Profile);
        if(!model.CheckAccess() || !model.IsFrozen || !Terrain.TryRelief(model,out Mesh,out var brush) ||
           !Layers(source,model,out decks,out StructureBytes))
            throw new NotSupportedException("Unknown terrain material");
        Texture=(BitmapSource)brush.ImageSource;
        Uv=brush.Viewport;
        MeshBytes=Mesh.Positions.Count*20L+Mesh.TriangleIndices.Count*4L;
        // Include every mip level, even for odd and non-square dimensions.
        for(int w=Width,h=Height;;w=Math.Max(1,w/2),h=Math.Max(1,h/2))
        {
            TextureBytes+=w*(long)h*4;
            if(w==1 && h==1)break;
        }
        buildings=source.BuildingsModel;
    }

    internal bool Matches(Terrain source,Model3DGroup other)=>ReferenceEquals(model,other) &&
        ReferenceEquals(buildings,source.BuildingsModel) &&
        revision==source.Revision && bounds==source.Bounds && light==source.Light && profile==source.Profile;
    internal UrbanMesh? City=>buildings is { Children.Count:>0 } ? UrbanMesh.Read(buildings) : null;
    internal UrbanMesh? Bridges=>decks==null?null:UrbanMesh.ReadDecks(decks);
    internal int Width=>Texture.PixelWidth;
    internal int Height=>Texture.PixelHeight;
    internal long Payload=>MeshBytes+TextureBytes;
    internal bool Compatible(SceneTile other)=>revision==other.revision && light==other.light && profile==other.profile;
    // A single oversized active mesh is legal. A neighbour may only be
    // retained inside the estimated geometry + mip-chain budget.
    internal bool CanKeep(SceneTile other)=>Compatible(other) && Payload+
        (ReferenceEquals(Mesh,other.Mesh)?0:other.MeshBytes)+
        (ReferenceEquals(Texture,other.Texture)?0:other.TextureBytes)<=Budget;

    // Store the original texture coordinates. The shader applies the brush
    // viewport so a change of texture resolution does not invalidate geometry.
    internal float[] Points()
    {
        var positions=Mesh.Positions;
        var coordinates=Mesh.TextureCoordinates;
        var data=GC.AllocateUninitializedArray<float>(checked(positions.Count*5));
        for(int i=0,j=0;i<positions.Count;i++)
        {
            var v=positions[i]; var t=coordinates[i];
            data[j++]=(float)v.X; data[j++]=(float)v.Y; data[j++]=(float)v.Z;
            data[j++]=(float)t.X;
            data[j++]=(float)t.Y;
        }
        return data;
    }
    internal int[] Faces()
    {
        var data=GC.AllocateUninitializedArray<int>(Mesh.TriangleIndices.Count);
        Mesh.TriangleIndices.CopyTo(data,0);
        return data;
    }
}
