"""Build a small input-dependent ONNX matte for native editor/decoder tests.

Not a trained foreground model: the score is 0.8 times normalized red.
This makes changing pixels and timestamps observable, unlike a constant output.
"""
import os
from pathlib import Path
import numpy as np
import onnx
import onnxruntime
from onnx import TensorProto as T, helper as h, numpy_helper as nh

folder = Path(os.environ["RUNNER_TEMP"]) / "matte-onnx-fixture"
folder.mkdir(exist_ok=True)
constants = {
    "red": np.array([0], dtype=np.int64),
    "spread": np.array(.229, dtype=np.float32),
    "mean": np.array(.485, dtype=np.float32),
    "zero": np.array(0., dtype=np.float32),
    "one": np.array(1., dtype=np.float32),
    "softness": np.array(.8, dtype=np.float32),
}
nodes = [
    h.make_node("Gather", ["input", "red"], ["channel"], axis=1),
    h.make_node("Mul", ["channel", "spread"], ["scaled"]),
    h.make_node("Add", ["scaled", "mean"], ["restored"]),
    h.make_node("Clip", ["restored", "zero", "one"], ["bounded"]),
    h.make_node("Mul", ["bounded", "softness"], ["alpha"]),
]
graph = h.make_graph(nodes, "pixel-dependent-matte-fixture",
    [h.make_tensor_value_info("input", T.FLOAT, [1, 3, 64, 64])],
    [h.make_tensor_value_info("alpha", T.FLOAT, [1, 1, 64, 64])],
    initializer=[nh.from_array(value, name) for name, value in constants.items()])
model = h.make_model(graph, opset_imports=[h.make_opsetid("", 13)])
model.ir_version = 8
onnx.checker.check_model(model)
path = folder / "matte.onnx"
onnx.save(model, path)
runtime = sorted((Path(onnxruntime.__file__).parent / "capi").glob("libonnxruntime.so*"))
if not runtime:
    raise RuntimeError("ONNX Runtime shared library missing")
with open(os.environ["GITHUB_ENV"], "a", encoding="utf-8") as output:
    output.write(f"KIWI_TEST_MATTE_MODEL={path}\nKIWI_ONNX_RUNTIME={runtime[0]}\n")
