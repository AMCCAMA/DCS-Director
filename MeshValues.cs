using System.Windows.Media.Media3D;
namespace Director;

internal static partial class ReliefMesh
{
    // Mesh grids fit in a single managed n*n array. Save the cell coordinates
    // in vertex order, without duplicating full positions and texture UVs.
    readonly record struct Cell(ushort X,ushort Y)
    {
        internal Cell(int x,int y):this(checked((ushort)x),checked((ushort)y)) { }
    }

    static MeshGeometry3D? FreezeMesh(Cell[] nodes,int count,ICollection<int> faces,
        float[] heights,int n,int texSize,double cell,CancellationToken token)
    {
        if(token.IsCancellationRequested)return null;
        int mid=(n-1)/2;
        double factor=(texSize-1d)/(n-1);
        var points=new Point3DCollection(new MeshValues<Point3D>(count,(output,start)=>
        {
            for(int i=0;i<count;i++)
            {
                var p=nodes[i];
                output[start+i]=new((p.X-mid)*cell,(mid-p.Y)*cell,heights[p.Y*n+p.X]);
            }
        }));
        if(token.IsCancellationRequested)return null;
        var uv=new PointCollection(new MeshValues<Point>(count,(output,start)=>
        {
            for(int i=0;i<count;i++)
            {
                var p=nodes[i];
                output[start+i]=new((p.X*factor+.5)/texSize,(p.Y*factor+.5)/texSize);
            }
        }));
        if(token.IsCancellationRequested)return null;
        var mesh=new MeshGeometry3D {Positions=points,TextureCoordinates=uv,TriangleIndices=new Int32Collection(faces)};
        if(token.IsCancellationRequested)return null;
        mesh.Freeze();
        return token.IsCancellationRequested?null:mesh;
    }

    // WPF collection constructors can materialize an ICollection<T> directly
    // via CopyTo. No WPF-owned array escapes the call. Enumeration remains
    // valid on runtimes which choose to enumerate instead.
    sealed class MeshValues<T>(int count,Action<T[],int> fill) : ICollection<T>
    {
        public int Count=>count;
        public bool IsReadOnly=>true;
        public void CopyTo(T[] array,int index)
        {
            ArgumentNullException.ThrowIfNull(array);
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            if(index>array.Length-count)throw new ArgumentException("Mesh destination is too small.",nameof(array));
            fill(array,index);
        }
        public IEnumerator<T> GetEnumerator()
        {
            var values=new T[count];
            fill(values,0);
            return ((IEnumerable<T>)values).GetEnumerator();
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
        public bool Contains(T item)=>this.Any(value=>EqualityComparer<T>.Default.Equals(value,item));
        void ICollection<T>.Add(T item)=>throw new NotSupportedException();
        bool ICollection<T>.Remove(T item)=>throw new NotSupportedException();
        void ICollection<T>.Clear()=>throw new NotSupportedException();
    }
}
