"""Exercise the C++ range selection used by the optional Android loader."""
from pathlib import Path
import subprocess
import tempfile
import unittest

from bound_prefetch import PREPARE, prepare


class PrefetchTests(unittest.TestCase):
    def test_unknown_loader_rejected(self):
        with self.assertRaises(ValueError):
            prepare(b"unrecognized source")

    def test_selection(self):
        # Execute the emitted fragment against synthetic tensor metadata.
        program = """
#include <algorithm>
#include <cassert>
#include <stdexcept>
#include <vector>
#include <utility>
#include <cstddef>
#define LLAMA_LOG_INFO(...)
using namespace std;
namespace llama_mmap { using ranges = vector<pair<size_t,size_t>>; }
using llama_mmap::ranges;
struct File { size_t size() const { return 8000000; } };
struct Lazy { ranges r; ranges for_file(int) { return r; } };
struct Weight { int idx; size_t offs, tensor; };
size_t ggml_nbytes(size_t t) { return t; }
ranges selectRanges(vector<pair<int,Weight>> weights_map, bool prefetch_size=true, Lazy lazy={}) {
    const File f{};
    const File *file=&f;
    int idx=1;
""" + PREPARE + """
    return cold;
}
int main() {
    vector<pair<int,Weight>> W{{0,{1,2000000,128}},{1,{1,1000000,128}},{2,{0,7000000,1000}}};
    assert((selectRanges(W)==ranges{{0,1000000},{2000128,8000000}}));
    assert(selectRanges(W,false).empty());
    assert((selectRanges(W,true,Lazy{{{0,1}}})==ranges{{0,1}}));
    assert(selectRanges({}).empty());
    assert(selectRanges({{1,{1,1024,7998000}}}).empty());
    assert((selectRanges({{1,{1,0,1024}}})==ranges{{1024,8000000}}));
    assert((selectRanges({{1,{1,7000000,1000000}}})==ranges{{0,7000000}}));
    try { selectRanges({{1,{1,7000000,size_t(-1)}}}); return 2; }
    catch (const runtime_error &) {}
}
"""
        with tempfile.TemporaryDirectory() as tmp:
            exe = Path(tmp) / "ranges"
            subprocess.run(["c++", "-std=c++17", "-x", "c++", "-", "-o", exe],
                           input=program, text=True, check=True)
            subprocess.run([exe], check=True)


if __name__ == "__main__":
    unittest.main()
