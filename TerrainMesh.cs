using System.Windows.Media.Media3D;
using static System.Math;
namespace Director;

internal static class TerrainMesh
{
    // Keep the texture at source resolution. The navigation mesh only
    // changes the number of submitted triangles, not the height queries.
    static (MeshGeometry3D geometry, double tolerance)? NavigationMesh(float[] display,int n,double width,CancellationToken ct)
    {
        int side = Min(n, 1025);
        if (n == side) return ReliefMesh.Create(display, n, width, ct, n, true);
        using var sample=new MapBuffer<float>(side);
        var points=sample.Data;
        for (int i = 0; i < side; i++) for (int j = 0; j < side; j++)
                points[i * side + j] = display[2 * (i * n + j)];
        return ReliefMesh.Create(points, side, width, ct, n, true);
    }
    internal static (MeshGeometry3D mesh, double tolerance, MeshGeometry3D? smaller)? Create(
        float[] display,int n,double width,bool motion,bool fine,
        Model3D? model,Model3D? moving,double tolerance,CancellationToken ct,bool singleMesh=false)
    {
        // Recolour a frozen mesh without uploading its triangles again.
        // Only the identical view, source, profile and revision qualify.
        if(model is Model3DGroup old && old.Children[0] is GeometryModel3D {Geometry:MeshGeometry3D mainMesh})
        {
            var previous=(moving as Model3DGroup)?.Children[0] as GeometryModel3D;
            return (mainMesh,tolerance,previous?.Geometry as MeshGeometry3D);
        }
        var result = motion ? NavigationMesh(display,n,width,ct) : ReliefMesh.Create(display, n, width, ct, n, fine:fine);
        if(result is not { } full || ct.IsCancellationRequested)return null;
        MeshGeometry3D? reduced = null;
        if(!motion && !singleMesh && full.geometry.TriangleIndices.Count > 450000)
        {
            if(NavigationMesh(display,n,width,ct) is not { } nav)return null;
            reduced=nav.geometry;
        }
        return (full.geometry, full.tolerance, reduced);
    }
}
