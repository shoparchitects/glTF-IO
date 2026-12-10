using glTFLoader.Schema;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Render;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace glTF_BinExporter
{
    enum RgbaChannel
    {
        Red = 0,
        Green = 1,
        Blue = 2,
        Alpha = 3,
    }

    class RhinoMaterialGltfConverter
    {
        public RhinoMaterialGltfConverter(glTFExportOptions options, bool binary, gltfSchemaDummy dummy, List<byte> binaryBuffer, RenderMaterial renderMaterial, LinearWorkflow workflow)
        {
            this.options = options;
            this.binary = binary;
            this.dummy = dummy;
            this.binaryBuffer = binaryBuffer;
            this.rhinoMaterial = renderMaterial.SimulatedMaterial(RenderTexture.TextureGeneration.Allow);
            this.renderMaterial = renderMaterial;
            this.workflow = workflow;
        }

        private glTFExportOptions options = null;
        private bool binary = false;
        private gltfSchemaDummy dummy = null;
        private List<byte> binaryBuffer = null;
        private LinearWorkflow workflow = null;

        private Rhino.DocObjects.Material rhinoMaterial = null;
        private RenderMaterial renderMaterial = null;

        public int AddMaterial()
        {
            string name = GlTFUtils.SanitizeName(renderMaterial.Name);
            if(string.IsNullOrWhiteSpace(name))
            {
                name = $"NNMat_{RhinoDocGltfConverter.NoNameMaterialCount}";
                RhinoDocGltfConverter.NoNameMaterialCount++;
            }

            // Prep
            glTFLoader.Schema.Material material = new glTFLoader.Schema.Material()
            {
                Name = name, //thl @ SHoP
                PbrMetallicRoughness = new glTFLoader.Schema.MaterialPbrMetallicRoughness(),
            };

            if (!rhinoMaterial.IsPhysicallyBased)
            {
                rhinoMaterial.ToPhysicallyBased();
            }

            Rhino.DocObjects.PhysicallyBasedMaterial pbr = rhinoMaterial.PhysicallyBased;

            // Textures
            Rhino.DocObjects.Texture metallicTexture = pbr.GetTexture(TextureType.PBR_Metallic);
            Rhino.DocObjects.Texture roughnessTexture = pbr.GetTexture(TextureType.PBR_Roughness);
            Rhino.DocObjects.Texture normalTexture = pbr.GetTexture(TextureType.Bump);
            Rhino.DocObjects.Texture occlusionTexture = pbr.GetTexture(TextureType.PBR_AmbientOcclusion);
            Rhino.DocObjects.Texture emissiveTexture = pbr.GetTexture(TextureType.PBR_Emission);
            Rhino.DocObjects.Texture opacityTexture = pbr.GetTexture(TextureType.Opacity);
            Rhino.DocObjects.Texture clearcoatTexture = pbr.GetTexture(TextureType.PBR_Clearcoat);
            Rhino.DocObjects.Texture clearcoatRoughessTexture = pbr.GetTexture(TextureType.PBR_ClearcoatRoughness);
            Rhino.DocObjects.Texture clearcoatNormalTexture = pbr.GetTexture(TextureType.PBR_ClearcoatBump);
            Rhino.DocObjects.Texture specularTexture = pbr.GetTexture(TextureType.PBR_Specular);

            HandleBaseColor(rhinoMaterial, material);

            bool hasMetalTexture = metallicTexture == null ? false : metallicTexture.Enabled;
            bool hasRoughnessTexture = roughnessTexture == null ? false : roughnessTexture.Enabled;

            if (hasMetalTexture || hasRoughnessTexture)
            {
                try
                {
                    material.PbrMetallicRoughness.MetallicRoughnessTexture = AddMetallicRoughnessTexture(rhinoMaterial);

                    float metallic = metallicTexture == null ? (float)pbr.Metallic : GetTextureWeight(metallicTexture);
                    float roughness = roughnessTexture == null ? (float)pbr.Roughness : GetTextureWeight(roughnessTexture);

                    material.PbrMetallicRoughness.MetallicFactor = metallic;
                    material.PbrMetallicRoughness.RoughnessFactor = roughness;
                }
                catch (Exception e)
                {
                    Console.WriteLine(e.Message);
                    RhinoApp.WriteLine("Error Grabbing Roughness... Skipping");
                }
                
            }
            else
            {
                material.PbrMetallicRoughness.MetallicFactor = (float)pbr.Metallic;
                material.PbrMetallicRoughness.RoughnessFactor = (float)pbr.Roughness;
            }

            if (normalTexture != null && normalTexture.Enabled)
            {
                try
                {
                    material.NormalTexture = AddTextureNormal(normalTexture);
                }
                catch (Exception e)
                {
                    Console.WriteLine(e.Message);
                    RhinoApp.WriteLine("Error Grabbing Normal Map... Skipping");
                }
            }

            if (occlusionTexture != null && occlusionTexture.Enabled)
            {
                try
                {
                    material.OcclusionTexture = AddTextureOcclusion(occlusionTexture);
                }
                catch (Exception e)
                {
                    Console.WriteLine(e.Message);
                    RhinoApp.WriteLine("Error Grabbing Occlusion Map... Skipping");
                }
            }

            if (emissiveTexture != null && emissiveTexture.Enabled)
            {
                try
                {
                    material.EmissiveTexture = AddTexture(emissiveTexture.FileReference.FullPath, true);

                    float emissionMultiplier = 1.0f;

                    var param = rhinoMaterial.RenderMaterial.GetParameter("emission-multiplier");

                    if (param != null)
                    {
                        emissionMultiplier = (float)Convert.ToDouble(param);
                    }

                    material.EmissiveFactor = new float[]
                    {
                    emissionMultiplier,
                    emissionMultiplier,
                    emissionMultiplier,
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e.Message);
                    RhinoApp.WriteLine("Error Grabbing Emissive Map... Skipping");
                }
            }
            else
            {
                try
                {
                    material.EmissiveFactor = new float[]
                    {
                    rhinoMaterial.PhysicallyBased.Emission.R,
                    rhinoMaterial.PhysicallyBased.Emission.G,
                    rhinoMaterial.PhysicallyBased.Emission.B,
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e.Message);
                    RhinoApp.WriteLine("Error Setting Emissive Factors... Skipping");
                }

            }

            //Extensions

            material.Extensions = new Dictionary<string, object>();

            //Opacity => Transmission https://github.com/KhronosGroup/glTF/blob/master/extensions/2.0/Khronos/KHR_materials_transmission/README.md

            glTFExtensions.KHR_materials_transmission transmission = new glTFExtensions.KHR_materials_transmission();

            if (opacityTexture != null && opacityTexture.Enabled)
            {
                //Transmission texture is stored in an images R channel
                //https://github.com/KhronosGroup/glTF/blob/master/extensions/2.0/Khronos/KHR_materials_transmission/README.md#properties
                try
                {
                    transmission.TransmissionTexture = GetSingleChannelTexture(opacityTexture, RgbaChannel.Red, true);
                    transmission.TransmissionFactor = GetTextureWeight(opacityTexture);
                }
                catch (Exception e)
                {
                    Console.WriteLine(e.Message);
                    RhinoApp.WriteLine("Error Grabbing Transmission... Skipping");
                }
            }
            else
            {
                transmission.TransmissionFactor = 1.0f - (float)pbr.Opacity;
            }

            material.Extensions.Add(glTFExtensions.KHR_materials_transmission.Tag, transmission);

            //Clearcoat => Clearcoat https://github.com/KhronosGroup/glTF/blob/master/extensions/2.0/Khronos/KHR_materials_clearcoat/README.md

            glTFExtensions.KHR_materials_clearcoat clearcoat = new glTFExtensions.KHR_materials_clearcoat();

            if(clearcoatTexture != null && clearcoatTexture.Enabled)
            {
                try
                {
                    clearcoat.ClearcoatTexture = AddTexture(clearcoatTexture.FileReference.FullPath, false);
                    clearcoat.ClearcoatFactor = GetTextureWeight(clearcoatTexture);

                }
                catch (Exception e)
                {
                    Console.WriteLine(e.Message);
                    RhinoApp.WriteLine("Error Grabbing Clearcoat... Skipping");
                }
            }
            else
            {
                clearcoat.ClearcoatFactor = (float)pbr.Clearcoat;
            }

            if(clearcoatRoughessTexture != null && clearcoatRoughessTexture.Enabled)
            {
                try
                {
                    clearcoat.ClearcoatRoughnessTexture = AddTexture(clearcoatRoughessTexture.FileReference.FullPath, false);
                    clearcoat.ClearcoatRoughnessFactor = GetTextureWeight(clearcoatRoughessTexture);
                }
                catch (Exception e)
                {
                    Console.WriteLine(e.Message);
                    RhinoApp.WriteLine("Error Grabbing Clearcoat Roughness... Skipping");
                }
            }
            else
            {
                clearcoat.ClearcoatRoughnessFactor = (float)pbr.ClearcoatRoughness;
            }

            if(clearcoatNormalTexture != null && clearcoatNormalTexture.Enabled)
            {
                try
                {
                    clearcoat.ClearcoatNormalTexture = AddTextureNormal(clearcoatNormalTexture);
                }
                catch (Exception e)
                {
                    Console.WriteLine(e.Message);
                    RhinoApp.WriteLine("Error Grabbing Clearcoat Normal... Skipping");
                }
            }

            material.Extensions.Add(glTFExtensions.KHR_materials_clearcoat.Tag, clearcoat);

            //Opacity IOR -> IOR https://github.com/KhronosGroup/glTF/tree/master/extensions/2.0/Khronos/KHR_materials_ior

            glTFExtensions.KHR_materials_ior ior = new glTFExtensions.KHR_materials_ior()
            {
                Ior = (float)pbr.OpacityIOR,
            };

            material.Extensions.Add(glTFExtensions.KHR_materials_ior.Tag, ior);

            //Specular -> Specular https://github.com/KhronosGroup/glTF/tree/master/extensions/2.0/Khronos/KHR_materials_specular

            glTFExtensions.KHR_materials_specular specular = new glTFExtensions.KHR_materials_specular();

            if(specularTexture != null && specularTexture.Enabled)
            {
                try
                {
                    //Specular is stored in the textures alpha channel
                    specular.SpecularTexture = GetSingleChannelTexture(specularTexture, RgbaChannel.Alpha, false);
                    specular.SpecularFactor = GetTextureWeight(specularTexture);
                }
                catch (Exception e)
                {
                    Console.WriteLine(e.Message);
                    RhinoApp.WriteLine("Error Grabbing Specular Texture... Skipping");
                }
            }
            else
            {
                specular.SpecularFactor = (float)pbr.Specular;
            }

            material.Extensions.Add(glTFExtensions.KHR_materials_specular.Tag, specular);

            return dummy.Materials.AddAndReturnIndex(material);
        }

        glTFLoader.Schema.TextureInfo GetSingleChannelTexture(Rhino.DocObjects.Texture texture, RgbaChannel channel, bool invert)
        {
            string path = texture.FileReference.FullPath;

            Bitmap bmp = new Bitmap(path);

            Bitmap final = new Bitmap(bmp.Width, bmp.Height);

            for (int i = 0; i < bmp.Width; i++)
            {
                for(int j = 0; j < bmp.Height; j++)
                {
                    Color4f color = new Color4f(bmp.GetPixel(i, j));

                    float value = color.L;

                    if(invert)
                    {
                        value = 1.0f - value;
                    }

                    Color colorFinal = GetSingleChannelColor(value, channel);

                    final.SetPixel(i, j, colorFinal);
                }
            }

            int textureIndex = GetTextureFromBitmap(final, false, channel == RgbaChannel.Alpha);

            glTFLoader.Schema.TextureInfo textureInfo = new glTFLoader.Schema.TextureInfo()
            {
                Index = textureIndex,
                TexCoord = 0,
            };

            return textureInfo;
        }

        private Color GetSingleChannelColor(float value, RgbaChannel channel)
        {
            int i = (int)(value * 255.0f);

            i = Math.Max(Math.Min(i, 255), 0);

            switch (channel)
            {
                case RgbaChannel.Alpha:
                    return Color.FromArgb(i, 0, 0, 0);
                case RgbaChannel.Red:
                    return Color.FromArgb(255, i, 0, 0);
                case RgbaChannel.Green:
                    return Color.FromArgb(255, 0, i, 0);
                case RgbaChannel.Blue:
                    return Color.FromArgb(255, 0, 0, i);
            }

            return Color.FromArgb(i, i, i, i);
        }

        void HandleBaseColor(Rhino.DocObjects.Material rhinoMaterial, glTFLoader.Schema.Material gltfMaterial)
        {
            Rhino.DocObjects.Texture baseColorDoc = rhinoMaterial.GetTexture(TextureType.PBR_BaseColor);
            Rhino.DocObjects.Texture alphaTextureDoc = rhinoMaterial.GetTexture(TextureType.PBR_Alpha);

            RenderTexture baseColorTexture = rhinoMaterial.RenderMaterial.GetTextureFromUsage(RenderMaterial.StandardChildSlots.PbrBaseColor);
            RenderTexture alphaTexture = rhinoMaterial.RenderMaterial.GetTextureFromUsage(RenderMaterial.StandardChildSlots.PbrAlpha);

            bool baseColorLinear = baseColorTexture == null ? false : IsLinear(baseColorTexture);

            bool hasBaseColorTexture = baseColorDoc == null ? false : baseColorDoc.Enabled;
            bool hasAlphaTexture = alphaTextureDoc == null ? false : alphaTextureDoc.Enabled;

            bool baseColorDiffuseAlphaForTransparency = rhinoMaterial.PhysicallyBased.UseBaseColorTextureAlphaForObjectAlphaTransparencyTexture;

            Color4f baseColor = rhinoMaterial.PhysicallyBased.BaseColor;

            if (workflow.PreProcessColors)
            {
                baseColor = Color4f.ApplyGamma(baseColor, workflow.PreProcessGamma);
            }

            if (!hasBaseColorTexture && !hasAlphaTexture)
            {
                setBaseColor();
            }
            else
            {
                RhinoApp.Write($"Encoding {baseColorDoc.FileName}");
                Console.Write($"Encoding {baseColorDoc.FileName}");

                try
                {
                    gltfMaterial.PbrMetallicRoughness.BaseColorTexture = CombineBaseColorAndAlphaTexture(baseColorTexture, alphaTexture, baseColorDiffuseAlphaForTransparency, baseColor, baseColorLinear, (float)rhinoMaterial.PhysicallyBased.Alpha, out bool hasAlpha);

                    if(gltfMaterial.PbrMetallicRoughness.BaseColorTexture == null)
                    {
                        setBaseColor();

                        RhinoApp.WriteLine();
                        RhinoApp.WriteLine("Skipping this material...");

                        return;
                    }

                    if (hasAlpha)
                    {
                        gltfMaterial.AlphaMode = glTFLoader.Schema.Material.AlphaModeEnum.BLEND;
                    }
                    else
                    {
                        gltfMaterial.AlphaMode = glTFLoader.Schema.Material.AlphaModeEnum.OPAQUE;
                    }
                }
                catch (Exception e)
                {
                    RhinoApp.WriteLine();
                    Console.WriteLine();
                    Console.WriteLine(e.Message);
                    RhinoApp.WriteLine("Skipping this material...");
                    Console.WriteLine("Skipping this material...");
                }
                
            }

            void setBaseColor()
            {
                gltfMaterial.PbrMetallicRoughness.BaseColorFactor = new float[]
                {
                    baseColor.R,
                    baseColor.G,
                    baseColor.B,
                    (float)rhinoMaterial.PhysicallyBased.Alpha,
                };

                if (rhinoMaterial.PhysicallyBased.Alpha == 1.0)
                {
                    gltfMaterial.AlphaMode = glTFLoader.Schema.Material.AlphaModeEnum.OPAQUE;
                }
                else
                {
                    gltfMaterial.AlphaMode = glTFLoader.Schema.Material.AlphaModeEnum.BLEND;
                }
            }
        }

        bool IsLinear(RenderTexture texture)
        {
            CustomRenderContentAttribute[] attribs = texture.GetType().GetCustomAttributes(typeof(CustomRenderContentAttribute), false) as CustomRenderContentAttribute[];
            
            if (attribs != null && attribs.Length > 0)
            {
                return attribs[0].IsLinear;
            }

            return texture.IsLinear();
        }

        glTFLoader.Schema.TextureInfo CombineBaseColorAndAlphaTexture(RenderTexture baseColorTexture, RenderTexture alphaTexture, bool baseColorDiffuseAlphaForTransparency, Color4f baseColor, bool baseColorLinear, float alpha, out bool hasAlpha)
        {
            hasAlpha = false;

            bool hasBaseColorTexture = baseColorTexture != null;
            bool hasAlphaTexture = alphaTexture != null;

            int baseColorWidth, baseColorHeight, baseColorDepth;
            baseColorWidth = baseColorHeight = baseColorDepth = 0;

            int alphaWidth, alphaHeight, alphaDepth;
            alphaWidth = alphaHeight = alphaDepth = 0;

            if (hasBaseColorTexture)
            {
                baseColorTexture.PixelSize(out baseColorWidth, out baseColorHeight, out baseColorDepth);
            }
            
            if (hasAlphaTexture)
            {
                alphaTexture.PixelSize(out alphaWidth, out alphaHeight, out alphaDepth);
            }

            int width = Math.Max(baseColorWidth, alphaWidth);
            int height = Math.Max(baseColorHeight, alphaHeight);

            if(width <= 0 || height <= 0)
            {
                RhinoApp.WriteLine($" - Invalid width or height - skipping this material");
                Console.WriteLine($" - Invalid width or height - skipping this material");

                return null;
            }

            int cappedWidth = CapDimension(width);
            int cappedHeight = CapDimension(height);

            if (cappedWidth != width || cappedHeight != height)
            {
                RhinoApp.WriteLine($" from {width}x{height} to {cappedWidth}x{cappedHeight}");
                Console.WriteLine($" from {width}x{height} to {cappedWidth}x{cappedHeight}");

                width = cappedWidth;
                height = cappedHeight;
            }
            else
            {
                RhinoApp.WriteLine($" staying {width}x{height}");
                Console.WriteLine($" staying {width}x{height}");

            }



            TextureEvaluator baseColorEvaluator = null;

            if (hasBaseColorTexture)
            {
                baseColorEvaluator = baseColorTexture.CreateEvaluator(RenderTexture.TextureEvaluatorFlags.Normal);
            }

            TextureEvaluator alphaTextureEvaluator = null;

            if (hasAlphaTexture)
            {
                alphaTextureEvaluator = alphaTexture.CreateEvaluator(RenderTexture.TextureEvaluatorFlags.Normal);
            }

            Bitmap bitmap = new Bitmap(width, height);

            for(int i = 0; i < width; i++)
            {
                for(int j = 0; j < height; j++)
                {
                    double x = (double)i / ((double)(width - 1));
                    double y = (double)j / ((double)(height - 1));

                    y = 1.0 - y;

                    Point3d uvw = new Point3d(x, y, 0.0);

                    Color4f baseColorOut = baseColor;

                    if (hasBaseColorTexture)
                    {
                        baseColorOut = baseColorEvaluator.GetColor(uvw, Vector3d.Zero, Vector3d.Zero);

                        if(baseColorLinear)
                        {
                            baseColorOut = Color4f.ApplyGamma(baseColorOut, workflow.PreProcessGamma);
                        }
                    }

                    if(!baseColorDiffuseAlphaForTransparency)
                    {
                        baseColorOut = new Color4f(baseColorOut.R, baseColorOut.G, baseColorOut.B, 1.0f);
                    }

                    float evaluatedAlpha = (float)alpha;

                    if (hasAlphaTexture)
                    {
                        Color4f alphaColor = alphaTextureEvaluator.GetColor(uvw, Vector3d.Zero, Vector3d.Zero);
                        evaluatedAlpha = alphaColor.L;
                    }
                    else if (baseColorOut.A != 1.0f) //thl @ SHoP addressing texture with alpha values
                    {
                        evaluatedAlpha = baseColorOut.A;
                    }

                    float alphaFinal = baseColor.A * evaluatedAlpha;

                    hasAlpha = hasAlpha || alphaFinal < 1.0f;

                    Color4f colorFinal = new Color4f(baseColorOut.R, baseColorOut.G, baseColorOut.B, alphaFinal);

                    bitmap.SetPixel(i, j, colorFinal.AsSystemColor());
                }
            }

            //Testing
            //bitmap.Save(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "out.png"));

            return GetTextureInfoFromBitmap(bitmap, true, hasAlpha);
        }

        private int AddTextureToBuffers(string texturePath, bool isColor)
        {
            return GetTextureFromBitmap(new Bitmap(texturePath), isColor, false);
        }

        private glTFLoader.Schema.TextureInfo AddTexture(string texturePath, bool isColor)
        {
            int textureIdx = AddTextureToBuffers(texturePath, isColor);

            return new glTFLoader.Schema.TextureInfo() { Index = textureIdx, TexCoord = 0 };
        }

        private glTFLoader.Schema.MaterialNormalTextureInfo AddTextureNormal(Rhino.DocObjects.Texture normalTexture)
        {
            int textureIdx = AddNormalTexture(normalTexture);

            float weight = GetTextureWeight(normalTexture);

            return new glTFLoader.Schema.MaterialNormalTextureInfo()
            {
                Index = textureIdx,
                TexCoord = 0,
                Scale = weight,
            };
        }

        private int AddNormalTexture(Rhino.DocObjects.Texture normalTexture)
        {
            Bitmap bmp = new Bitmap(normalTexture.FileReference.FullPath);

            if (!Rhino.BitmapExtensions.IsNormalMap(bmp, true, out bool pZ))
            {
                bmp = Rhino.BitmapExtensions.ConvertToNormalMap(bmp, true, out pZ);
            }

            return GetTextureFromBitmap(bmp, false, false);
        }

        private glTFLoader.Schema.MaterialOcclusionTextureInfo AddTextureOcclusion(Rhino.DocObjects.Texture texture)
        {
            int textureIdx = AddTextureToBuffers(texture.FileReference.FullPath, false);

            return new glTFLoader.Schema.MaterialOcclusionTextureInfo()
            {
                Index = textureIdx,
                TexCoord = 0,
                Strength = GetTextureWeight(texture),
            };
        }

        public glTFLoader.Schema.TextureInfo AddMetallicRoughnessTexture(Rhino.DocObjects.Material rhinoMaterial)
        {
            Rhino.DocObjects.Texture metalTexture = rhinoMaterial.PhysicallyBased.GetTexture(TextureType.PBR_Metallic);
            Rhino.DocObjects.Texture roughnessTexture = rhinoMaterial.PhysicallyBased.GetTexture(TextureType.PBR_Roughness);

            bool hasMetalTexture = metalTexture == null ? false : metalTexture.Enabled;
            bool hasRoughnessTexture = roughnessTexture == null ? false : roughnessTexture.Enabled;

            RenderTexture renderTextureMetal = null;
            RenderTexture renderTextureRoughness = null;

            int mWidth = 0;
            int mHeight = 0;
            int rWidth = 0;
            int rHeight = 0;

            // Get the textures
            if (hasMetalTexture)
            {
                renderTextureMetal = rhinoMaterial.RenderMaterial.GetTextureFromUsage(Rhino.Render.RenderMaterial.StandardChildSlots.PbrMetallic);
                renderTextureMetal.PixelSize(out mWidth, out mHeight, out int _w0);
            }

            if (hasRoughnessTexture)
            {
                renderTextureRoughness = rhinoMaterial.RenderMaterial.GetTextureFromUsage(RenderMaterial.StandardChildSlots.PbrRoughness);
                renderTextureRoughness.PixelSize(out rWidth, out rHeight, out int _w1);
            }

            int width = CapDimension(Math.Max(mWidth, rWidth));
            int height = CapDimension(Math.Max(mHeight, rHeight));

            TextureEvaluator evalMetal = null;
            TextureEvaluator evalRoughness = null;

            // Metal
            if (hasMetalTexture)
            {
                evalMetal = renderTextureMetal.CreateEvaluator(RenderTexture.TextureEvaluatorFlags.Normal);
            }

            // Roughness
            if (hasRoughnessTexture)
            {
                evalRoughness = renderTextureRoughness.CreateEvaluator(RenderTexture.TextureEvaluatorFlags.Normal);
            }

            // Copy Metal to the blue channel, roughness to the green
            var bitmap = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);

            for (var j = 0; j < height - 1; j += 1)
            {
                for (var i = 0; i < width - 1; i += 1)
                {
                    double x = (double)i / (double)(width - 1);
                    double y = (double)j / (double)(height - 1);

                    Point3d uvw = new Point3d(x, y, 0.0);

                    float g = 1.0f;
                    float b = 1.0f;

                    if (hasMetalTexture)
                    {
                        Color4f metal = evalMetal.GetColor(uvw, Vector3d.Zero, Vector3d.Zero);
                        b = metal.L; //grayscale maps, so we want lumonosity
                    }

                    if (hasRoughnessTexture)
                    {
                        Color4f roughnessColor = evalRoughness.GetColor(uvw, Vector3d.ZAxis, Vector3d.Zero);
                        g = roughnessColor.L; //grayscale maps, so we want lumonosity
                    }

                    Color4f color = new Color4f(0.0f, g, b, 1.0f);
                    bitmap.SetPixel(i, height - j - 1, color.AsSystemColor());
                }
            }

            return GetTextureInfoFromBitmap(bitmap, false, false);
        }

        private int CapDimension(int size)
        {
            return options.MaxTextureSize > 0 && size > options.MaxTextureSize ? options.MaxTextureSize : size;
        }

        private Bitmap CapSize(Bitmap bitmap)
        {
            int width = CapDimension(bitmap.Width);
            int height = CapDimension(bitmap.Height);

            if (width == bitmap.Width && height == bitmap.Height)
            {
                return bitmap;
            }

            return new Bitmap(bitmap, new Size(width, height));
        }

        // isColor: base color or emissive, as opposed to data maps. needsAlpha forces PNG.
        private ImageFormat GetImageFormat(bool isColor, bool needsAlpha)
        {
            if (needsAlpha)
            {
                return ImageFormat.Png;
            }

            switch (options.TextureFormat)
            {
                case TextureExportFormat.JpegForAll:
                    return ImageFormat.Jpeg;
                case TextureExportFormat.JpegForColor:
                    return isColor ? ImageFormat.Jpeg : ImageFormat.Png;
                default:
                    return ImageFormat.Png;
            }
        }

        private int GetTextureFromBitmap(Bitmap bitmap, bool isColor, bool needsAlpha)
        {
            var image = GetImageFromBitmap(CapSize(bitmap), GetImageFormat(isColor, needsAlpha));

            int imageIdx = dummy.Images.AddAndReturnIndex(image);

            var texture = new glTFLoader.Schema.Texture()
            {
                Source = imageIdx,
                Sampler = 0
            };

            return dummy.Textures.AddAndReturnIndex(texture);
        }

        private glTFLoader.Schema.TextureInfo GetTextureInfoFromBitmap(Bitmap bitmap, bool isColor, bool needsAlpha)
        {
            int textureIdx = GetTextureFromBitmap(bitmap, isColor, needsAlpha);

            return new glTFLoader.Schema.TextureInfo()
            {
                Index = textureIdx,
                TexCoord = 0
            };
        }

        private glTFLoader.Schema.Image GetImageFromBitmap(Bitmap bitmap, ImageFormat format)
        {
            if (binary)
            {
                return GetImageFromBitmapBinary(bitmap, format);
            }
            else
            {
                return GetImageFromBitmapText(bitmap, format);
            }
        }

        private static glTFLoader.Schema.Image.MimeTypeEnum GetMimeType(ImageFormat format)
        {
            return format.Equals(ImageFormat.Png) ? glTFLoader.Schema.Image.MimeTypeEnum.image_png : glTFLoader.Schema.Image.MimeTypeEnum.image_jpeg;
        }

        private glTFLoader.Schema.Image GetImageFromBitmapText(Bitmap bitmap, ImageFormat format)
        {
            byte[] imageBytes = GetImageBytes(bitmap, format);

            var textureBuffer = new glTFLoader.Schema.Buffer();

            textureBuffer.Uri = Constants.TextBufferHeader + Convert.ToBase64String(imageBytes);
            textureBuffer.ByteLength = imageBytes.Length;

            int textureBufferIdx = dummy.Buffers.AddAndReturnIndex(textureBuffer);

            // Create bufferviews
            var textureBufferView = new glTFLoader.Schema.BufferView()
            {
                Buffer = textureBufferIdx,
                ByteOffset = 0,
                ByteLength = textureBuffer.ByteLength,
            };
            int textureBufferViewIdx = dummy.BufferViews.AddAndReturnIndex(textureBufferView);

            return new glTFLoader.Schema.Image()
            {
                BufferView = textureBufferViewIdx,
                MimeType = GetMimeType(format),
            };
        }

        private glTFLoader.Schema.Image GetImageFromBitmapBinary(Bitmap bitmap, ImageFormat format)
        {
            byte[] imageBytes = GetImageBytes(bitmap, format);
            int imageBytesOffset = (int)binaryBuffer.Count;
            binaryBuffer.AddRange(imageBytes);

            // Create bufferviews
            var textureBufferView = new glTFLoader.Schema.BufferView()
            {
                Buffer = 0,
                ByteOffset = imageBytesOffset,
                ByteLength = imageBytes.Length,
            };
            int textureBufferViewIdx = dummy.BufferViews.AddAndReturnIndex(textureBufferView);

            return new glTFLoader.Schema.Image()
            {
                BufferView = textureBufferViewIdx,
                MimeType = GetMimeType(format),
            };
        }

        // ImageCodecInfo (JPEG quality) is unavailable in Rhino for Mac, so the platform's default quality is used.
        private byte[] GetImageBytes(Bitmap bitmap, ImageFormat format)
        {
            using (MemoryStream imageStream = new MemoryStream(4096))
            {
                bitmap.Save(imageStream, format);

                //Zero pad so its 4 byte aligned
                long mod = imageStream.Position % 4;
                imageStream.Write(Constants.Paddings[mod], 0, Constants.Paddings[mod].Length);

                return imageStream.ToArray();
            }
        }

        private float GetTextureWeight(Rhino.DocObjects.Texture texture)
        {
            texture.GetAlphaBlendValues(out double constant, out double a0, out double a1, out double a2, out double a3);

            return (float)constant;
        }

    }
}
