"""Build one loader object from the pinned source, without editing llama.cpp."""
from pathlib import Path
import hashlib
import subprocess

LOADER_SHA = '12278e676df787401f9bb32d68b1e643128eb0c1e0ffc8c631d7264d2fb1d166'
PREPARE = '''
            // A borrowed file can be an entire Android archive. Keep virtual
            // offsets unchanged. Exclude non-weight pages from eager I/O.
            llama_mmap::ranges cold = lazy.for_file(idx);
            if (prefetch_size && cold.empty()) {
                size_t begin = file->size(), end = 0;
                for (const auto & entry : weights_map) {
                    const auto & w = entry.second;
                    if (w.idx != idx) continue;
                    const size_t bytes = ggml_nbytes(w.tensor);
                    if (w.offs > file->size() || bytes > file->size() - w.offs) {
                        throw std::runtime_error("model weight outside file");
                    }
                    begin = std::min(begin, w.offs);
                    end = std::max(end, w.offs + bytes);
                }
                // Only packed models have a large unrelated prefix and suffix.
                if (begin < end && (begin >= 1048576 || file->size() - end >= 1048576)) {
                    if (begin) cold.emplace_back(0, begin);
                    if (end < file->size()) cold.emplace_back(end, file->size());
                    LLAMA_LOG_INFO("Pocket tensor prefetch %zu..%zu of %zu\\n", begin, end, file->size());
                }
            }
'''

def prepare(data):
    if hashlib.sha256(data).hexdigest() != LOADER_SHA:
        raise ValueError("expected the pinned llama.cpp loader")
    body = data.decode()
    start = body.index('            std::unique_ptr<llama_mmap> mapping', body.index('void llama_model_loader::init_mappings'))
    stop = body.index('            mmaps_used.emplace_back', start)
    if body[start:stop].count('lazy.for_file(idx)') != 1:
        raise ValueError("unexpected mapping code")
    return body[:start] + PREPARE + body[start:stop].replace('lazy.for_file(idx)', 'cold') + body[stop:]

def build_loader(root, device, compiler, out):
    loader = out / 'bounded-loader.cpp'
    obj = out / 'bounded-loader.o'
    loader.write_text(prepare((root / 'src/llama-model-loader.cpp').read_bytes()))
    paths = [root / 'src', device / 'llama/src', root / 'include', root / 'ggml/include']
    subprocess.run([compiler, '-std=c++17', '-O3', '-fPIC', '-fvisibility=hidden', '-fdata-sections',
        f'-ffile-prefix-map={out}=.', '-ffunction-sections', '-DNDEBUG', '-DGGML_USE_CPU', '-pthread', *['-I'+str(q) for q in paths],
        '-c', loader, '-o', obj], check=True)
    return obj
