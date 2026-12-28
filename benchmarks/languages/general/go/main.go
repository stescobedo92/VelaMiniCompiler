package main

import (
	"fmt"
	"math"
	"math/bits"
	"os"
	"slices"
	"strconv"
	"strings"
	"time"
)

func nextk(k int32) int32 { return int32(int64(k) * 48271 % 2147483647) }

type Parser struct {
	source   string
	position int
	total    float64
	items    int
}

func (p *Parser) value() {
	c := p.source[p.position]
	switch {
	case c == '{':
		p.position++
		for {
			p.text()
			p.position++
			p.value()
			d := p.source[p.position]
			p.position++
			if d == '}' {
				return
			}
		}
	case c == '[':
		p.position++
		for {
			p.value()
			d := p.source[p.position]
			p.position++
			if d == ']' {
				return
			}
		}
	case c == '"':
		p.text()
	case c == 't':
		p.position += 4
		p.items++
	default:
		p.number()
	}
}

func (p *Parser) text() {
	p.position++
	for p.source[p.position] != '"' {
		p.position++
		p.items++
	}
	p.position++
}

func (p *Parser) number() {
	number := 0.0
	c := p.source[p.position]
	for c >= '0' && c <= '9' {
		number = number*10 + float64(c-'0')
		p.position++
		c = p.source[p.position]
	}
	if c == '.' {
		p.position++
		scale := 0.1
		c = p.source[p.position]
		for c >= '0' && c <= '9' {
			number += float64(c-'0') * scale
			scale *= 0.1
			p.position++
			c = p.source[p.position]
		}
	}
	p.total += number
}

func tJson() int64 {
	var output strings.Builder
	output.WriteByte('[')
	k := int32(1)
	for i := 0; i < 80000; i++ {
		k = nextk(k)
		if i > 0 {
			output.WriteByte(',')
		}
		output.WriteString("{\"id\":")
		output.WriteString(strconv.Itoa(i))
		output.WriteString(",\"name\":\"item ")
		output.WriteString(strconv.Itoa(int(k % 1000)))
		output.WriteString("\",\"price\":")
		output.WriteString(strconv.Itoa(int(k % 500)))
		output.WriteString(".25,\"tags\":[\"a\",\"bc\"],\"active\":true}")
	}
	output.WriteByte(']')
	parser := Parser{source: output.String()}
	parser.value()
	return int64(parser.total) + int64(parser.items)
}

func heapPush(heap []int64, value int64) []int64 {
	heap = append(heap, value)
	i := len(heap) - 1
	for i > 0 {
		parent := (i - 1) / 2
		if heap[parent] <= value {
			break
		}
		heap[i] = heap[parent]
		i = parent
	}
	heap[i] = value
	return heap
}

func heapPop(heap []int64) (int64, []int64) {
	top := heap[0]
	last := heap[len(heap)-1]
	heap = heap[:len(heap)-1]
	count := len(heap)
	if count == 0 {
		return top, heap
	}
	i := 0
	for {
		child := 2*i + 1
		if child >= count {
			break
		}
		if child+1 < count && heap[child+1] < heap[child] {
			child++
		}
		if heap[child] >= last {
			break
		}
		heap[i] = heap[child]
		i = child
	}
	heap[i] = last
	return top, heap
}

func tDijkstra() int64 {
	n := int32(500)
	cost := make([]int32, n*n)
	distance := make([]int32, n*n)
	k := int32(1)
	for i := range cost {
		k = nextk(k)
		cost[i] = k%9 + 1
		distance[i] = math.MaxInt32
	}
	var heap []int64
	distance[0] = 0
	heap = heapPush(heap, 0)
	for len(heap) > 0 {
		var entry int64
		entry, heap = heapPop(heap)
		node, d := int32(entry%1048576), int32(entry/1048576)
		if d > distance[node] {
			continue
		}
		row, column := node/n, node%n
		for side := 0; side < 4; side++ {
			r, c := row, column
			switch side {
			case 0:
				r--
			case 1:
				r++
			case 2:
				c--
			default:
				c++
			}
			if r >= 0 && r < n && c >= 0 && c < n {
				next := r*n + c
				reached := d + cost[next]
				if reached < distance[next] {
					distance[next] = reached
					heap = heapPush(heap, int64(reached)*1048576+int64(next))
				}
			}
		}
	}
	total := int64(0)
	for _, d := range distance {
		total += int64(d)
	}
	return total
}

func tLife() int64 {
	n := 256
	cells := make([]int32, n*n)
	next := make([]int32, n*n)
	k := int32(1)
	for i := range cells {
		k = nextk(k)
		if k%3 == 0 {
			cells[i] = 1
		}
	}
	for round := 0; round < 200; round++ {
		for r := 0; r < n; r++ {
			up, down, row := (r+n-1)%n*n, (r+1)%n*n, r*n
			for c := 0; c < n; c++ {
				left, right := c-1, c+1
				if c == 0 {
					left = n - 1
				}
				if c == n-1 {
					right = 0
				}
				near := cells[up+left] + cells[up+c] + cells[up+right] + cells[row+left] + cells[row+right] + cells[down+left] + cells[down+c] + cells[down+right]
				if near == 3 || near == 2 && cells[row+c] == 1 {
					next[row+c] = 1
				} else {
					next[row+c] = 0
				}
			}
		}
		cells, next = next, cells
	}
	alive := int64(0)
	for i, c := range cells {
		alive += int64(c) * int64(i%7+1)
	}
	return alive
}

func tLz() int64 {
	n := 1000000
	data := make([]int32, n)
	k := int32(1)
	for i := range data {
		k = nextk(k)
		if i < 64 || k%16 == 0 {
			data[i] = k % 26
		} else {
			data[i] = data[i-31-int(k%2)]
		}
	}
	head := make([]int32, 65536)
	for i := range head {
		head[i] = -1
	}
	var tokens []int32
	i := 0
	for i < n {
		length, back := 0, 0
		if i+3 < n {
			hash := (data[i]*1489 + data[i+1]*331 + data[i+2]*31) % 65536
			candidate := int(head[hash])
			head[hash] = int32(i)
			if candidate >= 0 {
				for length < 255 && i+length < n && data[candidate+length] == data[i+length] {
					length++
				}
				back = i - candidate
			}
		}
		if length >= 4 {
			tokens = append(tokens, int32(back), int32(length))
			i += length
		} else {
			tokens = append(tokens, 0, data[i])
			i++
		}
	}
	copied := make([]int32, n)
	at := 0
	for t := 0; t < len(tokens); t += 2 {
		back, length := int(tokens[t]), tokens[t+1]
		if back == 0 {
			copied[at] = length
			at++
		} else {
			for j := int32(0); j < length; j++ {
				copied[at] = copied[at-back]
				at++
			}
		}
	}
	check := int64(0)
	for _, value := range copied {
		check = (check*31 + int64(value)) % 1000000007
	}
	return check + int64(len(tokens))
}

func tVm() int64 {
	code := []int32{0, 0, 2, 0, 0, 0, 2, 1, 1, 1, 0, 1500000, 6, 0, 7, 36, 1, 0, 1, 1, 0, 3, 4, 0, 3, 0, 0, 1000003, 5, 0, 2, 0, 8, 38, 9, 0, 9, 0, 1, 1, 0, 1, 3, 0, 2, 1, 8, 8}
	stack := make([]int32, 16)
	slots := make([]int32, 4)
	top, at := 0, int32(0)
	for {
		operation, argument := code[at], code[at+1]
		at += 2
		switch operation {
		case 0:
			stack[top] = argument
			top++
		case 1:
			stack[top] = slots[argument]
			top++
		case 2:
			top--
			slots[argument] = stack[top]
		case 3:
			top--
			stack[top-1] += stack[top]
		case 4:
			top--
			stack[top-1] *= stack[top]
		case 5:
			top--
			stack[top-1] %= stack[top]
		case 6:
			top--
			if stack[top-1] < stack[top] {
				stack[top-1] = 1
			} else {
				stack[top-1] = 0
			}
		case 7:
			top--
			if stack[top] == 0 {
				at = argument
			}
		case 8:
			at = argument
		default:
			return int64(slots[0])
		}
	}
}

func tBigint() int64 {
	limbs := []int64{1}
	for factor := int64(2); factor <= 5000; factor++ {
		carry := int64(0)
		for i := range limbs {
			value := limbs[i]*factor + carry
			limbs[i] = value % 1000000000
			carry = value / 1000000000
		}
		for carry > 0 {
			limbs = append(limbs, carry%1000000000)
			carry /= 1000000000
		}
	}
	digits := int64(0)
	for _, rest := range limbs {
		for rest > 0 {
			digits += rest % 10
			rest /= 10
		}
	}
	return digits
}

func right(x uint32, n int) uint32 { return bits.RotateLeft32(x, -n) }

func tHash32() int64 {
	seed := int32(1)
	constants := make([]uint32, 64)
	for i := range constants {
		seed = nextk(seed)
		constants[i] = uint32(seed)
	}
	state := make([]uint32, 8)
	for i := range state {
		seed = nextk(seed)
		state[i] = uint32(seed)
	}
	w := make([]uint32, 64)
	for block := uint32(0); block < 60000; block++ {
		for i := 0; i < 16; i++ {
			w[i] = block*2654435 + uint32(i)*40503
		}
		for i := 16; i < 64; i++ {
			s0 := right(w[i-15], 7) ^ right(w[i-15], 18) ^ (w[i-15] >> 3)
			s1 := right(w[i-2], 17) ^ right(w[i-2], 19) ^ (w[i-2] >> 10)
			w[i] = w[i-16] + s0 + w[i-7] + s1
		}
		a, b, c, d, e, f, g, h := state[0], state[1], state[2], state[3], state[4], state[5], state[6], state[7]
		for i := 0; i < 64; i++ {
			s1 := right(e, 6) ^ right(e, 11) ^ right(e, 25)
			choice := (e & f) ^ (^e & g)
			t1 := h + s1 + choice + constants[i] + w[i]
			s0 := right(a, 2) ^ right(a, 13) ^ right(a, 22)
			majority := (a & b) ^ (a & c) ^ (b & c)
			h, g, f, e, d, c, b, a = g, f, e, d+t1, c, b, a, t1+s0+majority
		}
		state[0] += a
		state[1] += b
		state[2] += c
		state[3] += d
		state[4] += e
		state[5] += f
		state[6] += g
		state[7] += h
	}
	result := uint32(0)
	for _, s := range state {
		result ^= s
	}
	return int64(result)
}

type Edge struct{ from, to, weight int32 }

func rootOf(parents []int32, x int32) int32 {
	for parents[x] != x {
		parents[x] = parents[parents[x]]
		x = parents[x]
	}
	return x
}

func tKruskal() int64 {
	n := int32(100000)
	k := int32(1)
	var edges []Edge
	for i := 0; i < 400000; i++ {
		k = nextk(k)
		a := k % n
		k = nextk(k)
		b := k % n
		k = nextk(k)
		edges = append(edges, Edge{a, b, k % 1000000})
	}
	slices.SortFunc(edges, func(a, b Edge) int { return int(a.weight - b.weight) })
	parents := make([]int32, n)
	for i := range parents {
		parents[i] = int32(i)
	}
	total := int64(0)
	for _, edge := range edges {
		a, b := rootOf(parents, edge.from), rootOf(parents, edge.to)
		if a != b {
			parents[a] = b
			total += int64(edge.weight)
		}
	}
	return total
}

type Tree struct {
	key         int32
	left, right *Tree
}

func tBst() int64 {
	k := nextk(1)
	root := &Tree{key: k}
	depth := int64(0)
	for i := 0; i < 200000; i++ {
		k = nextk(k)
		node := root
		for k != node.key {
			depth++
			side := &node.right
			if k < node.key {
				side = &node.left
			}
			if *side == nil {
				*side = &Tree{key: k}
				break
			}
			node = *side
		}
	}
	return depth
}

func tKnapsack() int64 {
	capacity := int32(100000)
	best := make([]int32, capacity+1)
	k := int32(1)
	for item := 0; item < 200; item++ {
		k = nextk(k)
		weight := k%5000 + 1
		k = nextk(k)
		value := k%1000 + 1
		for c := capacity; c >= weight; c-- {
			taken := best[c-weight] + value
			if taken > best[c] {
				best[c] = taken
			}
		}
	}
	return int64(best[capacity])
}

func tLu() int64 {
	n := 450
	a := make([]float64, n*n)
	k := int32(1)
	for i := range a {
		k = nextk(k)
		a[i] = float64(k%1000)/10 + 1
	}
	sum := 0.0
	for c := 0; c < n; c++ {
		pivot := c
		for r := c + 1; r < n; r++ {
			if math.Abs(a[r*n+c]) > math.Abs(a[pivot*n+c]) {
				pivot = r
			}
		}
		if pivot != c {
			for j := 0; j < n; j++ {
				a[c*n+j], a[pivot*n+j] = a[pivot*n+j], a[c*n+j]
			}
		}
		diagonal := a[c*n+c]
		sum += math.Abs(diagonal)
		for r := c + 1; r < n; r++ {
			factor := a[r*n+c] / diagonal
			for j := c; j < n; j++ {
				a[r*n+j] -= float64(factor * a[c*n+j])
			}
		}
	}
	return int64(sum * 10)
}

type Usage struct {
	name            string
	order, requests int
	bytes           int64
}

func tLogs() int64 {
	var output strings.Builder
	k := int32(1)
	for i := 0; i < 100000; i++ {
		k = nextk(k)
		output.WriteString("2026-01-02 user")
		output.WriteString(strconv.Itoa(int(k % 2000)))
		output.WriteString(" GET /page/")
		output.WriteString(strconv.Itoa(i % 50))
		output.WriteString(" 200 ")
		output.WriteString(strconv.Itoa(int(k % 10000)))
		output.WriteByte('\n')
	}
	usages := map[string]*Usage{}
	for _, line := range strings.Split(output.String(), "\n") {
		if line == "" {
			continue
		}
		fields := strings.Split(line, " ")
		usage := usages[fields[1]]
		if usage == nil {
			usage = &Usage{name: fields[1], order: len(usages)}
			usages[fields[1]] = usage
		}
		bytes, _ := strconv.Atoi(fields[5])
		usage.requests++
		usage.bytes += int64(bytes)
	}
	sorted := make([]*Usage, 0, len(usages))
	for _, usage := range usages {
		sorted = append(sorted, usage)
	}
	slices.SortFunc(sorted, func(a, b *Usage) int {
		if a.bytes != b.bytes {
			if a.bytes > b.bytes {
				return -1
			}
			return 1
		}
		return a.order - b.order
	})
	result := int64(0)
	for _, usage := range sorted {
		result = (result*31 + usage.bytes + int64(usage.requests) + int64(len(usage.name))) % 1000000007
	}
	return result
}

func tCollatz() int64 {
	longest, best := 0, 0
	for start := 1; start < 300000; start++ {
		n := int64(start)
		steps := 0
		for n != 1 {
			if n%2 == 0 {
				n /= 2
			} else {
				n = 3*n + 1
			}
			steps++
		}
		if steps > longest {
			longest, best = steps, start
		}
	}
	return int64(best)*1000 + int64(longest)
}

type Token struct {
	kind  int
	value float64
}

func tRpn() int64 {
	tokens := []Token{{0, 1}}
	k := int32(1)
	for i := 0; i < 200000; i++ {
		k = nextk(k)
		tokens = append(tokens, Token{0, float64(k % 100)}, Token{min(int(k%4), 2) + 1, 0})
	}
	stack := make([]float64, 8)
	total := 0.0
	for round := 0; round < 20; round++ {
		top := 0
		for _, token := range tokens {
			switch token.kind {
			case 0:
				stack[top] = token.value
				top++
			case 1:
				top--
				stack[top-1] += stack[top]
			case 2:
				top--
				stack[top-1] -= stack[top]
			default:
				top--
				stack[top-1] = (stack[top-1] + stack[top]) * 0.5
			}
		}
		total += stack[0]
	}
	return int64(total * 10)
}

func run(name string, f func() int64) {
	if len(os.Args) > 1 && os.Args[1] != name {
		return
	}
	best := math.MaxFloat64
	r := int64(0)
	for i := 0; i < 5; i++ {
		start := time.Now()
		r = f()
		best = math.Min(best, float64(time.Since(start).Nanoseconds())/1e6)
	}
	fmt.Printf("%s %.1f %d\n", name, best, r)
}

func main() {
	run("json", tJson)
	run("dijkstra", tDijkstra)
	run("life", tLife)
	run("lz", tLz)
	run("vm", tVm)
	run("bigint", tBigint)
	run("hash32", tHash32)
	run("kruskal", tKruskal)
	run("bst", tBst)
	run("knapsack", tKnapsack)
	run("lu", tLu)
	run("logs", tLogs)
	run("collatz", tCollatz)
	run("rpn", tRpn)
}
