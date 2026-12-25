"""Spatial candidates. Keep the first 200k pairs at most, even for pathological dense cases."""

import heapq
import spatial as geo
from perception import pair_key


def sweep(view):
    nodes = [view.nodes[i] for i in view.parts if view.nodes[i].screen_box]
    outer = geo.merge([n.screen_box for n in nodes])
    if not nodes:
        return 0, iter(())
    ax = min(
        range(3),
        key=lambda i: (
            sum(n.screen_box[i + 3] - n.screen_box[i] for n in nodes)
            / max(outer[i + 3] - outer[i], geo.TOL)
        ),
    )
    nodes.sort(key=lambda n: (n.screen_box[ax], n.name))
    first = (ax + 1) % 3
    second = (ax + 2) % 3

    def pairs():
        active = {}
        by_end = []
        tol = geo.TOL
        for n in nodes:
            x = n.screen_box
            while by_end and by_end[0][0] < x[ax] - tol:
                active.pop(heapq.heappop(by_end)[1])
            for k, y in active.items():
                if (
                    x[first + 3] + tol < y[first]
                    or y[first + 3] + tol < x[first]
                    or x[second + 3] + tol < y[second]
                    or y[second + 3] + tol < x[second]
                    or geo.gap(x, y) > tol
                ):
                    continue
                yield pair_key(n.id, k)
            heapq.heappush(by_end, (x[ax + 3], n.id))
            active[n.id] = x

    return ax, pairs()


def index(view):
    if view._candidates is not None:
        return view._candidates
    axis, pairs = sweep(view)

    def remembering():
        temp = []
        for k in pairs:
            if temp is not None:
                if len(temp) < 200_000:
                    temp.append(k)
                else:
                    temp = None
            yield k
        if temp is not None:
            view._candidates = axis, tuple(temp)

    return axis, remembering()
