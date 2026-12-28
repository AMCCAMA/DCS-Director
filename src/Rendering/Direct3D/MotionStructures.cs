using System.Runtime.CompilerServices;
using System.Windows.Media.Media3D;
using Vortice.Direct3D11;

namespace Director;

internal sealed partial class UrbanMesh
{
    internal long Bytes=>Nodes.LongLength*16+Indices.LongLength*4;

    // BridgeDeck.Build emits opaque flat quads with the very same diffuse
    // material on the back. Reversing the winding also reverses the normal
    // in BuildingVertex. MotionFacade keeps one face for either view.
    static readonly ConditionalWeakTable<Model3DGroup,UrbanMesh> bridges=new();
    internal static UrbanMesh ReadDecks(Model3DGroup group)=>bridges.GetValue(group,
        static g=>new UrbanMesh(g.Children.Cast<GeometryModel3D>().ToArray()));

    UrbanMesh(GeometryModel3D[] parts)
    {
        Nodes=new Node[parts.Sum(part=>((MeshGeometry3D)part.Geometry).Positions.Count)];
        Indices=new int[checked(2*parts.Sum(part=>((MeshGeometry3D)part.Geometry).TriangleIndices.Count))];
        int vertex=0,index=0;
        foreach(var part in parts)
        {
            var mesh=(MeshGeometry3D)part.Geometry;
            var brush=(SolidColorBrush)((DiffuseMaterial)part.Material).Brush;
            var rgb=brush.Color;
            int colour=rgb.R<<16|rgb.G<<8|rgb.B;
            int first=vertex;
            foreach(var point in mesh.Positions)
                Nodes[vertex++]=new(new((float)point.X,(float)point.Y,(float)point.Z),colour);
            var faces=mesh.TriangleIndices;
            for(int i=0;i<faces.Count;i+=3)
            {
                int a=first+faces[i],b=first+faces[i+1],c=first+faces[i+2];
                Indices[index++]=a;Indices[index++]=b;Indices[index++]=c;
                Indices[index++]=a;Indices[index++]=c;Indices[index++]=b;
            }
        }
    }
}

internal static partial class GpuTerrain
{
    // Geometry is owned by the device's material cache, just like ground
    // textures. These per-layer bindings borrow it for the current draw.
    sealed class MotionStructures
    {
        readonly Batch decks=new("bridge"),buildings=new("city");
        sealed class Batch(string kind)
        {
            Rasterizer.CityBuffers? buffers;
            uint count;
            internal void Prepare(ID3D11Device device,ID3D11DeviceContext context,UrbanMesh? mesh,
                int request,MaterialResidency cache,bool behind)
            {
                if(mesh==null){Reset();return;}
                if(buffers?.Matches(mesh)==true)return;
                count=(uint)mesh.Indices.Length;
                buffers=cache.Find<Rasterizer.CityBuffers>(mesh);
                if(buffers!=null)
                {
                    RenderCounters.Count("material."+kind+".hits");
                    RenderCounters.Add("material."+kind+".reusedBytes",mesh.Bytes);
                    return;
                }
                using var upload=RenderTrace.Measure("d3d."+kind,request);
                buffers=cache.Store(mesh,mesh.Bytes,false,new Rasterizer.CityBuffers(device,context,mesh),behind);
                MaterialUploadAudit.Mesh(mesh,kind,mesh.Nodes,mesh.Indices);
                RenderCounters.Count("material."+kind+".uploads");
                RenderCounters.Add("material."+kind+".bytes",mesh.Bytes);
            }
            internal void Draw(ID3D11DeviceContext context)
            {
                if(buffers==null)return;
                buffers.Bind(context);
                context.Draw(count,0);
            }
            internal void Reset()=>buffers=null;
        }
        internal void Prepare(ID3D11Device device,ID3D11DeviceContext context,SceneTile tile,
            int request,MaterialResidency cache,bool behind)
        {
            decks.Prepare(device,context,tile.Bridges,request,cache,behind);
            buildings.Prepare(device,context,tile.City,request,cache,behind);
        }
        internal void Draw(ID3D11DeviceContext context)
        {
            decks.Draw(context);
            buildings.Draw(context);
            context.VSUnsetShaderResource(3);
            context.VSUnsetShaderResource(4);
        }
        internal void Reset()
        {
            decks.Reset();
            buildings.Reset();
        }
    }
}
