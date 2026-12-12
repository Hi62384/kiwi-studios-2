"""Deterministic mock ONNX outputs for testing the C# inference ABI and workspace.
These are not trained models or evidence of pose-estimation accuracy."""
import os
from pathlib import Path
import numpy as np
import onnx
import onnxruntime
from onnx import helper as h, TensorProto as T

root = Path(os.environ["RUNNER_TEMP"]) / "tracking-onnx-fixtures"
root.mkdir(exist_ok=True)
def make(name, input_type, input_shape, outputs):
    nodes, infos = [], []
    for key, value in outputs.items():
        array = np.asarray(value, dtype=np.float32)
        tensor = onnx.numpy_helper.from_array(array)
        nodes.append(h.make_node("Constant", [], [key], value=tensor))
        infos.append(h.make_tensor_value_info(key, T.FLOAT, list(array.shape)))
    model = h.make_model(h.make_graph(nodes, name,
        [h.make_tensor_value_info("input", input_type, input_shape)], infos),
        opset_imports=[h.make_opsetid("", 13)])
    model.ir_version = 8
    onnx.checker.check_model(model)
    path = root / (name + ".onnx")
    onnx.save(model, path)
    return path

body = np.asarray([(.25 + i*.02, .2 + (i%3)*.08, .95 if i != 10 else .1) for i in range(17)], dtype=np.float32)
face = [(.2,.3),(.3,.3),(.7,.3),(.8,.3),(.5,.48),(.5,.56),(.44,.55),(.56,.55),
        (.34,.7),(.66,.7),(.5,.65),(.5,.75),(.17,.23),(.25,.19),(.33,.23),
        (.67,.23),(.75,.19),(.83,.23)]
face += [(.15 + i*.043, .8 + .07*np.sin(i*np.pi/16)) for i in range(17)]
multi = np.zeros((1,6,56),dtype=np.float32)
for row,x in enumerate((.25,.75)):
    for j in range(17):
        multi[0,row,j*3:j*3+3] = [.25 + j*.025, x + (j%2)*.02, .97]
    multi[0,row,51:] = [.22,x-.10,.72,x+.10,.98]
env = {
    "KIWI_TEST_BODY_MODEL": make("body",T.UINT8,[1,192,192,3],{"output":body.reshape(1,1,17,3)}),
    "KIWI_TEST_FACE_MODEL": make("face",T.FLOAT,[1,3,60,60],{"output":np.asarray(face).reshape(1,70)}),
    "KIWI_TEST_HEAD_MODEL": make("head",T.FLOAT,[1,3,60,60],{"fc_y":[[22]],"fc_p":[[-11]],"fc_r":[[7]]}),
    "KIWI_TEST_MULTI_MODEL": make("multi",T.UINT8,[1,256,256,3],{"output":multi}),
}
runtime = sorted((Path(onnxruntime.__file__).parent / "capi").glob("libonnxruntime.so*"))
if not runtime:
    raise RuntimeError("ONNX Runtime C library not found in wheel")
env["KIWI_ONNX_RUNTIME"] = runtime[0]
with open(os.environ["GITHUB_ENV"], "a", encoding="utf-8") as stream:
    for key,value in env.items():
        stream.write(f"{key}={value}\n")
