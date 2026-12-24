package main

import (
	"fmt"
	"math"
	"os"
	"slices"
	"strconv"
	"strings"
	"time"
)

func nextk(k int32) int32 { return int32(int64(k) * 48271 % 2147483647) }
func fib(n int32) int32 {
	if n < 2 {
		return n
	}
	return fib(n-1) + fib(n-2)
}

func tFib() int64 { return int64(fib(40)) }
func tSieve() int64 {
	n := 20000000
	a := make([]bool, n+1)
	c := 0
	for i := 2; i <= n; i++ {
		if !a[i] {
			c++
			for j := i * i; j <= n; j += i {
				a[j] = true
			}
		}
	}
	return int64(c)
}

func tMatrix() int64 {
	n := 512
	a := make([]float64, n*n)
	b := make([]float64, n*n)
	c := make([]float64, n*n)
	for i := range a {
		a[i] = float64(i % 7)
		b[i] = float64(i % 5)
	}
	for i := 0; i < n; i++ {
		for k := 0; k < n; k++ {
			x := a[i*n+k]
			for j := 0; j < n; j++ {
				c[i*n+j] += x * b[k*n+j]
			}
		}
	}
	s := 0.0
	for _, x := range c {
		s += x
	}
	return int64(s)
}

type Body struct{ x, y, z, vx, vy, vz, m float64 }

func tNbody() int64 {
	b := []Body{}
	for i := 0; i < 5; i++ {
		f := float64(i)
		b = append(b, Body{f*1.5 + 1, f * 0.7, f * 0.3, 0.01 * f, 0.02 * f, 0.03, 1.0 + f})
	}
	for s := 0; s < 2000000; s++ {
		for i := 0; i < 5; i++ {
			p := &b[i]
			for j := i + 1; j < 5; j++ {
				q := &b[j]
				dx, dy, dz := p.x-q.x, p.y-q.y, p.z-q.z
				d := dx*dx + dy*dy + dz*dz
				g := 0.001 / (d * math.Sqrt(d))
				p.vx -= dx * q.m * g
				p.vy -= dy * q.m * g
				p.vz -= dz * q.m * g
				q.vx += dx * p.m * g
				q.vy += dy * p.m * g
				q.vz += dz * p.m * g
			}
		}
		for i := range b {
			p := &b[i]
			p.x += 0.001 * p.vx
			p.y += 0.001 * p.vy
			p.z += 0.001 * p.vz
		}
	}
	return int64(b[0].x * 1e6)
}

func tMap() int64 {
	m := map[int32]int32{}
	k := int32(1)
	for i := int32(0); i < 2000000; i++ {
		k = int32(int64(k) * 48271 % 2147483647)
		m[k] = i
	}
	s := int64(0)
	k = 1
	for i := 0; i < 2000000; i++ {
		k = int32(int64(k) * 48271 % 2147483647)
		s += int64(m[k])
	}
	return s
}

type Node struct{ l, r *Node }

func mk(d int) *Node {
	if d == 0 {
		return &Node{}
	}
	return &Node{mk(d - 1), mk(d - 1)}
}

func count(n *Node) int {
	if n.l == nil {
		return 1
	}
	return 1 + count(n.l) + count(n.r)
}

func tTrees() int64 {
	s := 0
	for i := 0; i < 20; i++ {
		s += count(mk(17))
	}
	return int64(s)
}

func tFannkuch() int64 {
	n := 10
	p1 := make([]int32, n)
	p := make([]int32, n)
	c := make([]int32, n)
	var checksum, best, index int32
	r := n
	for i := range p1 {
		p1[i] = int32(i)
	}
	for {
		for r != 1 {
			c[r-1] = int32(r)
			r--
		}
		for i := 0; i < n; i++ {
			p[i] = p1[i]
		}
		flips := int32(0)
		k := p[0]
		for k != 0 {
			lo, hi := int32(0), k
			for lo < hi {
				t := p[lo]
				p[lo] = p[hi]
				p[hi] = t
				lo++
				hi--
			}
			flips++
			k = p[0]
		}
		if flips > best {
			best = flips
		}
		if index%2 == 0 {
			checksum += flips
		} else {
			checksum -= flips
		}
		for {
			if r == n {
				return int64(checksum)*1000 + int64(best)
			}
			first := p1[0]
			for i := 0; i < r; i++ {
				p1[i] = p1[i+1]
			}
			p1[r] = first
			c[r]--
			if c[r] > 0 {
				break
			}
			r++
		}
		index++
	}
}

func cell(i, j int32) float64 { return 1.0 / float64((i+j)*(i+j+1)/2+i+1) }
func mul(n int, v, o []float64) {
	for i := 0; i < n; i++ {
		s := 0.0
		for j := 0; j < n; j++ {
			s += cell(int32(i), int32(j)) * v[j]
		}
		o[i] = s
	}
}

func mult(n int, v, o []float64) {
	for i := 0; i < n; i++ {
		s := 0.0
		for j := 0; j < n; j++ {
			s += cell(int32(j), int32(i)) * v[j]
		}
		o[i] = s
	}
}

func tSpectral() int64 {
	n := 1000
	u := make([]float64, n)
	v := make([]float64, n)
	t := make([]float64, n)
	for i := range u {
		u[i] = 1
	}
	for i := 0; i < 10; i++ {
		mul(n, u, t)
		mult(n, t, v)
		mul(n, v, t)
		mult(n, t, u)
	}
	a, b := 0.0, 0.0
	for i := 0; i < n; i++ {
		a += u[i] * v[i]
		b += v[i] * v[i]
	}
	return int64(math.Sqrt(a/b) * 1e9)
}

func tMandelbrot() int64 {
	n := 1000
	inside := 0
	for y := 0; y < n; y++ {
		ci := 2.0*float64(y)/float64(n) - 1.0
		for x := 0; x < n; x++ {
			cr := 2.0*float64(x)/float64(n) - 1.5
			zr, zi := 0.0, 0.0
			i := 0
			for i < 50 && zr*zr+zi*zi <= 4.0 {
				t := zr*zr - zi*zi + cr
				zi = 2.0*zr*zi + ci
				zr = t
				i++
			}
			if i == 50 {
				inside++
			}
		}
	}
	return int64(inside)
}

func place(row, n int, c, l, r []bool) int {
	if row == n {
		return 1
	}
	total := 0
	for k := 0; k < n; k++ {
		if !c[k] && !l[row+k] && !r[row-k+n] {
			c[k] = true
			l[row+k] = true
			r[row-k+n] = true
			total += place(row+1, n, c, l, r)
			c[k] = false
			l[row+k] = false
			r[row-k+n] = false
		}
	}
	return total
}

func tQueens() int64 {
	n := 12
	return int64(place(0, n, make([]bool, n), make([]bool, 2*n), make([]bool, 2*n+1)))
}

func qs(a []int32, first, last int) {
	lo, hi := first, last
	p := a[(first+last)/2]
	for lo <= hi {
		for a[lo] < p {
			lo++
		}
		for a[hi] > p {
			hi--
		}
		if lo <= hi {
			t := a[lo]
			a[lo] = a[hi]
			a[hi] = t
			lo++
			hi--
		}
	}
	if first < hi {
		qs(a, first, hi)
	}
	if lo < last {
		qs(a, lo, last)
	}
}

func tQuicksort() int64 {
	n := 1000000
	a := make([]int32, n)
	k := int32(1)
	for i := range a {
		k = nextk(k)
		a[i] = k
	}
	qs(a, 0, n-1)
	s := int64(0)
	for i := 0; i < n; i += 1000 {
		s += int64(a[i])
	}
	return s
}

func tLevenshtein() int64 {
	n := 5000
	a := make([]int32, n)
	b := make([]int32, n)
	k := int32(1)
	for i := 0; i < n; i++ {
		k = nextk(k)
		a[i] = k % 26
		k = nextk(k)
		b[i] = k % 26
	}
	p := make([]int32, n+1)
	c := make([]int32, n+1)
	for j := range p {
		p[j] = int32(j)
	}
	for i := 1; i <= n; i++ {
		c[0] = int32(i)
		for j := 1; j <= n; j++ {
			x := p[j-1]
			if a[i-1] != b[j-1] {
				x++
			}
			if p[j]+1 < x {
				x = p[j] + 1
			}
			if c[j-1]+1 < x {
				x = c[j-1] + 1
			}
			c[j] = x
		}
		p, c = c, p
	}
	return int64(p[n])
}

func tCrc() int64 {
	t := make([]uint32, 256)
	for i := range t {
		c := uint32(i)
		for k := 0; k < 8; k++ {
			if c&1 != 0 {
				c = (c >> 1) ^ 3988292384
			} else {
				c = c >> 1
			}
		}
		t[i] = c
	}
	d := make([]uint32, 1000000)
	for i := range d {
		d[i] = uint32(i * 7 % 256)
	}
	crc := uint32(4294967295)
	for r := 0; r < 40; r++ {
		for i := 0; i < len(d); i++ {
			crc = (crc >> 8) ^ t[(crc^d[i])&255]
		}
	}
	return int64(crc)
}

type Shape interface{ area(s float64) float64 }
type Square struct{ side float64 }
type Circle struct{ r float64 }
type Triangle struct{ b, h float64 }

func (x *Square) area(s float64) float64   { return x.side * x.side * s }
func (x *Circle) area(s float64) float64   { return 3.0 * x.r * x.r * s }
func (x *Triangle) area(s float64) float64 { return x.b * x.h * 0.5 * s }
func tShapes() int64 {
	v := []Shape{}
	k := int32(1)
	for i := 0; i < 1000; i++ {
		k = nextk(k)
		d := float64(k % 10)
		if k%3 == 0 {
			v = append(v, &Square{d})
		} else if k%3 == 1 {
			v = append(v, &Circle{d})
		} else {
			v = append(v, &Triangle{d, 2})
		}
	}
	total := 0.0
	for r := 0; r < 20000; r++ {
		s := float64(r % 4)
		for _, x := range v {
			total += x.area(s)
		}
	}
	return int64(total)
}

func tGraph() int64 {
	n := 200000
	e := make([][]int32, n)
	k := int32(1)
	for i := 0; i < n*5; i++ {
		k = nextk(k)
		e[i%n] = append(e[i%n], k%int32(n))
	}
	total := int64(0)
	for r := 0; r < 4; r++ {
		d := make([]int32, n)
		for i := range d {
			d[i] = -1
		}
		q := []int32{int32(r)}
		d[r] = 0
		for h := 0; h < len(q); h++ {
			x := q[h]
			for _, y := range e[x] {
				if d[y] < 0 {
					d[y] = d[x] + 1
					q = append(q, y)
				}
			}
		}
		for _, x := range d {
			total += int64(x)
		}
	}
	return total
}

func tWords() int64 {
	m := map[string]int32{}
	k := int32(1)
	for i := 0; i < 1000000; i++ {
		k = nextk(k)
		m["word"+strconv.Itoa(int(k%5000))]++
	}
	most := int32(0)
	for i := 0; i < 5000; i++ {
		c := m["word"+strconv.Itoa(i)]
		if c > most {
			most = c
		}
	}
	return int64(most)
}

func apply(v []int64, f func(int64) int64) int64 {
	t := int64(0)
	for _, x := range v {
		t += f(x)
	}
	return t
}

func tClosures() int64 {
	v := make([]int64, 10000)
	for i := range v {
		v[i] = int64(i)
	}
	t := int64(0)
	for r := 0; r < 3000; r++ {
		add := int64(r)
		t += apply(v, func(x int64) int64 { return x%7 + add })
	}
	return t
}

func run(n string, f func() int64) {
	if len(os.Args) > 1 && os.Args[1] != n {
		return
	}
	best := 1e9
	var r int64
	for i := 0; i < 5; i++ {
		a := time.Now()
		r = f()
		best = math.Min(best, float64(time.Since(a).Microseconds())/1000)
	}
	fmt.Printf("%s %.1f %d\n", n, best, r)
}

type sale struct{ id, total int32 }

func tSort() int64 {
	sales := []sale{}
	k := int32(1)
	for i := int32(0); i < 500000; i++ {
		k = nextk(k)
		sales = append(sales, sale{i, k % 100000})
	}
	slices.SortFunc(sales, func(a, b sale) int {
		if a.total != b.total {
			return int(a.total - b.total)
		}
		return int(a.id - b.id)
	})
	result := int64(0)
	for _, s := range sales {
		result = (result*31 + int64(s.id)) % 1000000007
	}
	return result
}

func tText() int64 {
	var output strings.Builder
	k := int32(1)
	for i := 0; i < 200000; i++ {
		k = nextk(k)
		output.WriteString(strconv.Itoa(i))
		output.WriteString(";item ")
		output.WriteString(strconv.Itoa(int(k % 1000)))
		output.WriteByte(';')
		output.WriteString(strconv.Itoa(int(k)))
		output.WriteByte('\n')
	}
	total := int64(0)
	for _, line := range strings.Split(output.String(), "\n") {
		if line != "" {
			fields := strings.Split(line, ";")
			first, _ := strconv.Atoi(fields[0])
			last, _ := strconv.Atoi(fields[2])
			total += int64(first) + int64(len(fields[1])) + int64(last)
		}
	}
	return total
}

func main() {
	run("fib", tFib)
	run("sieve", tSieve)
	run("matrix", tMatrix)
	run("nbody", tNbody)
	run("map", tMap)
	run("trees", tTrees)
	run("fannkuch", tFannkuch)
	run("spectral", tSpectral)
	run("mandelbrot", tMandelbrot)
	run("queens", tQueens)
	run("quicksort", tQuicksort)
	run("levenshtein", tLevenshtein)
	run("crc", tCrc)
	run("shapes", tShapes)
	run("graph", tGraph)
	run("words", tWords)
	run("closures", tClosures)
	run("sort", tSort)
	run("text", tText)
}
